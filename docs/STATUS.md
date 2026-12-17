# Project status

**2026-12-17 · Mandelbrot and Julia deep zoom is committed on the local branch `feature/deep-zoom-perturbation`.** It has not been merged or pushed. The code passed its [desktop check](#desktop-check), and a [review](#review-findings) found problems that remain open. The next step is to [fix the black image beyond `1e13×`](#next-action).

## Which version is here?

The implementation is commit `a1bfa6b`. The branch starts from `b7bb39e`, which added the original brief. `main` and a clone from GitHub lack the implementation until the branch is merged and pushed. To check what you have, run these read-only commands at the repository root.

```powershell
git status --short --branch --untracked-files=all
git log --oneline b7bb39e..HEAD
git ls-files -- MandelbrotGpu/DeepView.cs MandelbrotGpu/PerturbationOrbit.cs MandelbrotGpu/PerturbationShader.cs MandelbrotGpu.Tests/DeepZoomTests.cs
```

Expect **four paths** from the last command. If any are missing, switch to the branch before resuming.

## Verified baseline

- On 2026-12-17 a clean clone of `a1bfa6b` built in Release without warnings. On an RTX 4060 with driver 621.47, 44 core and 32 GPU tests passed and none were skipped. The test change before it, `4dded41`, passed all 71 tests.
- Framework-dependent publish of the same sources succeeded before the commit, and `MandelbrotGpu.dll` had the [recorded hash](workflows/handoff-codex-perturbation.md#local-evidence).
- An earlier CPU-only run passed 44 and skipped 32. It was not repeated.
- [Results and artifact hashes](workflows/handoff-codex-perturbation.md#implementation-status) cover correctness at extreme zoom and timing at ordinary zoom. Representative deep zoom timings remain open, apart from the single view in the [review findings](#review-findings).
- [Precision limits](../MandelbrotGpu/ARCHITECTURE.md#perturbation-for-mandelbrot-and-julia) include basic coloring in perturbation mode and an FP64 fallback for Burning Ship, Tricorn and Celtic.

## Desktop check

Every row of the [desktop check](TESTING.md#desktop-check) passed on 2026-12-17, and the application caused no failed step. This completes the roadmap item [Verify the desktop experience](ROADMAP.md#verify-the-desktop-experience).

The check used the published build above on the same RTX 4060, with OpenGL 4.3, Windows 11 and 100% display scaling. The main window's client area was 1281 × 1281. A script operated the app's real windows, so nobody has judged how the controls feel.

| Area | Result |
| --- | --- |
| Side panels, preset `6`, `M`, `N` and `U` | Status and settings agreed after each render. |
| Rapid pan and zoom with `G`, `O` and `Space` | Settled images equaled a forced recompute in 2D and 3D, near `5e6×` and `1e46×`. |
| `F9` example | `1e+45x`, `AUTO: Perturbation`, detail at the boundary and rounded center labels. |
| Picking and bookmarks | Double-clicks in 2D, on the 3D terrain and beside it selected the expected points. `B`, `R` and `F9` restored the exact center, zoom and camera with an identical image. A bookmark also survived a restart of the app. |
| `F12` and `Shift+F12` | The PNG files opened and the JSON files matched the latest bookmark. Supersampling rendered 2562 × 2562. |
| Fallback labels | Basic coloring with Orbit Trap. FP64 fallback with Burning Ship. |
| `Esc` during a heavy render | Exit code 0 in about 0.2 seconds with FP64 and with perturbation, logged as `CleanExit (Cancelled)`. |

The first row was repeated in full, because a scripted click missed a check box and one reading came during the freeze described below. The evidence is in `V:\runs\dot-net-and-gpu-mandelbrot\desktop-check--eihp` on the original machine. Start with `summary.md`, which also lists the failed attempts. `hashes.json` has the checksums.

## Found during the check

None of these fail the check, and nothing was changed. The first two concern perturbation. The others were already in `b7bb39e`.

- **Freeze on first use** — The window stops responding for about a second while the first perturbation shader compiles. Until then the status panel shows the previous precision and `Ready`. The graphics driver caches the shader for later runs.
- **Slow at high iteration counts** — Preset `6` with forced perturbation and 3,200 iterations took about 13 seconds at 1024 × 1024, against 0.2 seconds with FP64. The window stayed responsive. Auto selects DF64 for that view.
- **Mirrored view** — The positive real axis points left in 2D and in the default 3D view. In 2D, `A` moves the view right and `D` moves it left.
- **Swedish keyboard** — In the main window, `+` zooms out and `-` does nothing. The numeric keypad works. This was tested with simulated key codes.
- **Settings panel** — `Auto Iter` ignored the Windows automation interface that screen readers use. The other check boxes are connected the same way. The labels `Adaptive Res (O)` and `Switch 2D (Space)` are cut off.

## Review findings

The code was reviewed on 2026-12-17 before it was committed. These five problems were reproduced by running the built code on the RTX 4060, with a hidden window and VSync off. None are fixed. The last one was already in `b7bb39e`.

- **Black image beyond `1e13×`** — In a detailed view, each zoom step replaces the image with a black preview until the full render finishes. That took 25 seconds at 1024 × 1024. The preview stops at 89 iterations, and the first pixel in that view escapes after about 2,065. FP64 previews are black there too, but the full render followed within half a second.
- **Slow render** — The same view at `1e13×` took 26 seconds with perturbation and 0.5 seconds with forced FP64. At `1e16×` and `1e20×` it was unfinished after 60 seconds.
- **Lost zoom steps** — From `1e10×`, a click uses the zoom of the displayed image instead of the latest request. Two quick double-clicks zoomed 2.5× instead of 6.25×, and a click to center undid a zoom step that was still rendering.
- **Needless recompute** — With orbit-based coloring on, every change of a visual setting restarts a finished perturbation render.
- **Erased bookmarks** — One unreadable entry in `bookmarks.json` makes the next save overwrite all the others. An older build cannot read a bookmark saved with forced perturbation.

Four smaller findings come from reading the code. The fallback for Burning Ship, Tricorn and Celtic shows a limit warning even at `1×`. Orbit-based coloring stops the reuse of compute surfaces in perturbation. The reference orbit advances only 2 ms per frame, which delays the first preview. The state dump from `P` and `last-dispatch.log` show rounded coordinates.

The evidence is in `V:\runs\dot-net-and-gpu-mandelbrot\deep-zoom-review--r4vd` on the original machine. Start with `summary.md`, which has the exact view.

## Next action

Keep a useful image on screen while perturbation renders beyond `1e13×`, and shorten that render. Start from the first two [review findings](#review-findings) and the [measurement proposal](ROADMAP.md#measure-representative-deep-views). Do this before the branch is merged.

AMD and Intel drivers, a live tagged release, other window sizes and display scaling, and hands-on use remain unverified. [Further work](ROADMAP.md) is optional.
