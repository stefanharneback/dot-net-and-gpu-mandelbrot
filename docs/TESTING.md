# Testing

Use PowerShell at the repository root on Windows with the .NET 10 SDK. Start with the check that exercises your change. A successful build alone cannot validate a shader compiled at runtime.

## Build and test

```powershell
dotnet restore MandelbrotGpu.slnx
dotnet build MandelbrotGpu.slnx -c Release --no-restore -m:1
dotnet test MandelbrotGpu.slnx -c Release --no-build -m:1 --verbosity normal
```

Run each command after the previous one succeeds. Rebuild after source edits before reusing `--no-build`. Record the revision, local differences, passed, failed and skipped counts. See [previous results](STATUS.md#verified-baseline) for comparison.

## Focused checks

Run any of these after a Release build. Substitute a class or method from the [file map](INDEX.md#file-map) in the name filter. Check that the filter matched tests.

```powershell
# Exact navigation, GPU perturbation and shader source invariants
dotnet test MandelbrotGpu.slnx -c Release --no-build --filter 'FullyQualifiedName~DeepZoomTests|FullyQualifiedName~ShaderInvariantTests'

# Hardware only, including the three GPU cases in DeepZoomTests
dotnet test MandelbrotGpu.slnx -c Release --no-build --filter 'TestCategory=GPU' --verbosity normal

# Hardware-independent tests only
dotnet test MandelbrotGpu.slnx -c Release --no-build --filter 'TestCategory!=GPU'
```

[GpuTestRunner](../MandelbrotGpu.Tests/GpuTestRunner.cs) needs a working OpenGL 4.3 context. It can report skipped tests when the context is unavailable or `MANDELBROTGPU_SKIP_GPU_TESTS=1`. The [CI workflow](../.github/workflows/ci.yml) runs the full command. Check actual skips before claiming hardware coverage. To exercise the explicit skip path and restore the previous process setting, use the following block.

```powershell
$previousSkip = $env:MANDELBROTGPU_SKIP_GPU_TESTS
try {
    $env:MANDELBROTGPU_SKIP_GPU_TESTS = '1'
    dotnet test MandelbrotGpu.slnx -c Release --no-build --verbosity normal
}
finally {
    $env:MANDELBROTGPU_SKIP_GPU_TESTS = $previousSkip
}
```

For compute, shader, renderer or app-loop changes, follow the focused run with the full hardware-backed suite and the desktop check. Look for uniform barriers, CPU reference agreement, split-pass parity, cancellation, bounded allocations and correct frame publication. Report any unavailable checks.

## Desktop check

Use an isolated **empty, writable** directory for this run. Keep personal `bookmarks.json`, captures and diagnostic logs separate. The commands below assume `$runDir` is the absolute path of that directory, reserved for this run. Publish from the repository root.

```powershell
if (-not $runDir -or -not (Test-Path -LiteralPath $runDir -PathType Container)) { throw 'Set $runDir to a reserved directory.' }
if (Get-ChildItem -LiteralPath $runDir -Force) { throw 'Use an empty directory.' }
dotnet publish MandelbrotGpu/MandelbrotGpu.csproj -c Release --no-restore --self-contained false -o $runDir
```

After successful publish, put this JSON array in a new `bookmarks.json` in that folder. It uses the boundary at `(-2, 0)` from [DeepZoomTests](../MandelbrotGpu.Tests/DeepZoomTests.cs). The numeric fields let older readers load a rounded view.

```json
[
  {
    "version": 1, "name": "Deep edge", "savedUtc": "1970-01-01T00:00:00Z",
    "fractalKind": "Mandelbrot", "centerX": -2, "centerY": 0, "zoom": 1e45,
    "centerXExact": "-2", "centerYExact": "0", "zoomExact": "1e45",
    "maxIterations": 96, "autoIterationsEnabled": false, "heightScale": 1,
    "juliaConstantX": 0, "juliaConstantY": 0, "paletteIndex": 0,
    "precisionMode": "Auto", "isTopDownMode": true,
    "cameraAzimuth": 0, "cameraElevation": 0, "cameraDistance": 3,
    "cameraTargetX": 0, "cameraTargetY": 0, "cameraTargetZ": 0
  }
]
```

Launch with the run directory as the working directory. Wait for refinement to finish before comparing states.

```powershell
Push-Location -LiteralPath $runDir
try {
    & .\MandelbrotGpu.exe
}
finally {
    Pop-Location
}
```

| Action | Expected result |
| --- | --- |
| Start in Mandelbrot. Try preset `6`, FP64 via `M`, profiles via `N` and auto-iterations via `U`. | Both side panels are usable. The settings and status agree after each render. |
| Pan and zoom rapidly. Change tiers with `G`, toggle adaptive resolution with `O` and switch views with `Space`. | The latest request finishes. No stale tiles or mismatched height range remain. |
| Press `F9` to load the example. | The top-down view shows `1e+45x`, Auto selects perturbation and the image has detail at the boundary. Center labels are rounded. |
| Press `1`, then switch between 3D and 2D with `Space`. Hold `+` and then `-` on the main keyboard. | The large round bulb is left of the main cardioid in both views. In 2D, `D` moves the view right. `+` zooms in and `-` zooms out, also on a non-US keyboard layout. |
| Press `3` and turn on auto-iterations with `U`. Hold `+` on the numeric keypad until the zoom passes `1e13×`. | The window never turns black. Each step shows a preview before the full image. Areas that are dark in a preview are also dark in the finished image. |
| Pan briefly, then double-click off center. Press `B`, reset with `R` and reload with `F9`. | The latest bookmark restores the selected point and zoom. Repeat in 3D with `Space` to check both picking paths. |
| Capture with `F12` and `Shift+F12` without moving. | Both PNG files open. Each JSON file matches the latest saved `centerXExact`, `centerYExact` and `zoomExact`. Supersampling can fall back to native size. |
| Select an orbit-based coloring mode in perturbation. Switch to Burning Ship and force perturbation. | Status reports basic coloring for the first case and FP64 fallback for the second. |
| Start a heavy render and exit with `Esc`. | No new fatal error. If written, `last-dispatch.log` ends with a clean status of `CleanExit` or `CleanExit (Cancelled)`. |

Record device, driver, revision, window size, first failed step and any evidence location. Keep raw captures and logs outside Git. Repeat on other drivers when available.

## Performance comparison

```powershell
dotnet test MandelbrotGpu.slnx -c Release --no-build -m:1 --filter 'FullyQualifiedName~PerfProposal_MatchedBaselineBenchmark' --logger 'console;verbosity=detailed'
```

Compare repeated runs on the same GPU, driver, framebuffer, profile and compute resolution. Separate warm and cold runs, first-frame latency, completion latency and GPU time. Record actual draw counts and any skipped tests. The [preset 6 measurements](workflows/handoff-codex-perturbation.md#compatibility-benchmark) exercise DF64 and FP64. Use [separate workloads](ROADMAP.md#measure-representative-deep-views) to time perturbation.

## Documentation checks

For documentation-only changes, check local links and section anchors, compare example commands and filters to the solution and tests, and run `git diff --check`. Inspect new files separately because the diff omits untracked files.
