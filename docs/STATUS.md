# Project status

**2026-12-18 · Mandelbrot and Julia deep zoom is on the branch `feature/deep-zoom-perturbation`, which is also on GitHub. It has not been merged.** The problems from the [review](#review-findings) are fixed, and deep views no longer turn black and render 20 to 30 times faster. The branch passed its repeated [desktop check](#desktop-check), apart from one row that could not be repeated. Merging into `main` needs the owner's approval.

## Which version is here?

The branch starts from `b7bb39e`, which added the original brief. Its latest commit contains the work. `main` lacks the implementation until the branch is merged. To check what you have, run these read-only commands at the repository root.

```powershell
git status --short --branch --untracked-files=all
git log --oneline b7bb39e..HEAD
git ls-files -- MandelbrotGpu/DeepView.cs MandelbrotGpu/PerturbationOrbit.cs MandelbrotGpu/PerturbationShader.cs MandelbrotGpu.Tests/DeepZoomTests.cs
```

Expect **four paths** from the last command. If any are missing, switch to the branch before resuming.

## Verified baseline

- On 2026-12-17 and 2026-12-18 a clean clone built every code commit on the branch in Release without warnings, and every test passed with none skipped. For `00fe57f` that was 46 core and 37 GPU tests on an RTX 4060 with driver 621.47.
- The implementation commit `a1bfa6b` passed 44 core and 32 GPU tests. Its framework-dependent publish had the [recorded hash](workflows/handoff-codex-perturbation.md#local-evidence). An earlier CPU-only run passed 44 and skipped 32. It was not repeated.
- [Precision limits](../MandelbrotGpu/ARCHITECTURE.md#perturbation-for-mandelbrot-and-julia) include basic coloring in perturbation mode and an FP64 fallback for Burning Ship, Tricorn and Celtic.

## Deep zoom timings

Measured on 2026-12-17 on the RTX 4060 at 1024 × 1024, in a hidden window without VSync unless a rate is given. The view is the Seahorse Valley detail from the review. Before is `a1bfa6b` and after is `852fb51`.

| View | Before | After |
| --- | --- | --- |
| `1e13×`, Auto | 25.7 s, black until done | 1.0 s, preview after 0.1 s |
| `1e13×` at 60 Hz | 55 s or more, calculated | 1.2 s |
| `1e16×` | Unfinished after 60 s | 4.0 s |
| `1e20×` | Unfinished after 60 s | 3.3 s |
| `1e28×` | Not measured | 6.8 s |
| Preset `6`, forced perturbation, 3,200 iterations, 144 Hz | 17.2 s | 0.59 s, against 0.23 s with FP64 |
| A zoom step past `1e13×` in the app | Black for 25 s | Preview after 0.06 s, done after 1.0 s |
| Compiling the perturbation shader | 0.7 to 1.6 s | 20 ms up to `3e150×`, about 0.7 s beyond |

The new kernel's images match the old one's. Between 0.04% and 0.12% of the pixels differ by more than 0.01. They are chaotic points, and both kernels are equally far from a 170-bit CPU reference there. Up to `1e150×` every pixel agrees within one millionth. While a navigation key is held, the app shows 11 to 26 pictures per second at `1e13×` and 5 to 9 at `1e16×` and `1e20×`. Computing the reference orbit dominates there, see the [roadmap](ROADMAP.md#reuse-the-reference-orbit-while-navigating).

In `00fe57f` a preview waits longer in views where the escapes spread widely. At `1.5e11×` the share of unfinished pixels in the preview fell from 60% to 5%, and the preview took a few tens of milliseconds longer. Other timings stayed within the variation between runs.

The evidence is in `V:\runs\dot-net-and-gpu-mandelbrot\deep-zoom-fixes--m6tz` on the original machine. Start with `summary.md`. Another program kept up to ten of the twelve processor cores busy during the measurements, so frame times vary.

## Desktop check

On 2026-12-18 the [desktop check](TESTING.md#desktop-check) passed on the published build of `00fe57f`, apart from the picking row. It ran on the same RTX 4060 with OpenGL 4.3 and Windows 11, on a 3440 × 1440 display at 100% scaling with a second display connected. The main window's client area was 1281 × 1281. A script operated the app's real windows, so nobody has judged how the controls feel.

| Area | Result on `00fe57f` |
| --- | --- |
| Side panels, preset `6`, `M`, `N` and `U` | Status and settings agreed after each render, 43 of 43 sub-checks. A mouse click on `Auto Iter` turned it on and the next one turned it off. |
| Rapid pan and zoom with `G`, `O` and `Space` | Settled images equaled a forced recompute in 2D and 3D, near `5e6×` and `1e46×`. |
| `F9` example | `1e+45x`, `AUTO: Perturbation`, detail at the boundary and rounded center labels. |
| Zooming past `1e13×`, a new row | The window never turned black, and beyond `1e12×` at least 85% of it was lit. Every capture while the key was held showed a preview. The three darkest previews, 24% to 32% lit, show a small copy of the set. The finished images of those views are just as dark. |
| Picking and bookmarks | The double-clicks were not repeated, see below. A saved view and a restart of the app restored the exact view with an identical image. |
| `F12` and `Shift+F12` | The PNG files opened and the JSON files matched the latest bookmark. |
| Fallback labels | Basic coloring with Orbit Trap. FP64 fallback with Burning Ship. |
| `Esc` during a heavy render | Exit code 0 with FP64 and with perturbation, logged as `CleanExit (Cancelled)`. |

**Not repeated** — The double-clicks need the mouse pointer, and a virtual machine held it during most of the run. They passed earlier that night on `40ec0e9`, 17 of 17. That commit differs from `00fe57f` only in when a preview is shown. The double-clicks on the 3D terrain surface last ran on `a1bfa6b`, 10 of 10.

The run on `40ec0e9` found a preview at `1.5e11×` that was 26% lit while the finished image was 91% lit. `00fe57f` fixes it. The evidence is in `V:\runs\dot-net-and-gpu-mandelbrot\desktop-check--q2wn` on the original machine. Start with `summary.md`, which also lists the failed attempts. The earlier check of `a1bfa6b` is in `V:\runs\dot-net-and-gpu-mandelbrot\desktop-check--eihp`.

## Found during the check

The first two are fixed in `852fb51`. The others were already in `b7bb39e` and remain open.

- **Freeze on first use** — The first perturbation shader took about a second to compile while the window stopped responding. The new kernel compiles in about 20 ms. Beyond `3e150×` the slower kernel still takes about 0.7 seconds the first time.
- **Slow at high iteration counts** — See the [timings](#deep-zoom-timings).
- **Mirrored view** — The positive real axis points left in 2D and in the default 3D view. In 2D, `A` moves the view right and `D` moves it left.
- **Swedish keyboard** — In the main window, `+` zooms out and `-` does nothing. The numeric keypad works. This was tested with simulated key codes.
- **Settings panel** — `Auto Iter` ignored the Windows automation interface that screen readers use. The other check boxes are connected the same way. The labels `Adaptive Res (O)` and `Switch 2D (Space)` are cut off.

## Review findings

The code was reviewed on 2026-12-17. Each fix has tests. Those for the last three failed on the code before the fix.

- **Black image beyond `1e13×`** — Fixed in `852fb51`. The preview continues until it shows the view, or until two seconds have passed with nothing to show. In that case the image on screen stays.
- **Slow render** — Fixed in `852fb51`.
- **Lost zoom steps** — Fixed in `082918c`. A click now takes only the center from the displayed image.
- **Needless recompute** — Fixed in `17789ac`. The status shows basic coloring without a new render.
- **Erased bookmarks** — Fixed in `2d0ab39`. Unreadable entries are skipped when loading and kept when saving. A file that is not a JSON array is left unchanged, and the save reports it. An older build still cannot read a bookmark saved with forced perturbation.

Of the four smaller findings, the reference orbit now uses the rest of the frame budget. Three remain open. The fallback for Burning Ship, Tricorn and Celtic shows a limit warning even at `1×`. Orbit-based coloring stops the reuse of compute surfaces in perturbation. The state dump from `P` and `last-dispatch.log` show rounded coordinates.

The review evidence is in `V:\runs\dot-net-and-gpu-mandelbrot\deep-zoom-review--r4vd` on the original machine.

## Found during the fixes

- **A log write for every render** — The app writes `last-dispatch.log` whenever a heavy render starts, which means every frame while navigating. In a trace of 288 frames on the busy test machine, a write took 19 ms on average and up to 690 ms. That was more than all other work in the update step. This was already in `b7bb39e`.

## Next action

Merge the branch into `main` once the owner approves it.

The double-clicks of the desktop check, AMD and Intel drivers, a live tagged release, other window sizes and display scaling, and hands-on use remain unverified on the current commit. [Further work](ROADMAP.md) is optional.
