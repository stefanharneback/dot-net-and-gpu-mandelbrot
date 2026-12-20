# Project status

**2026-12-20 · The branch `feature/smoother-navigation` makes deep navigation smoother and fixes the mirrored view, the Swedish `+` and `-` keys and a navigation speed that depended on the frame rate.** It is pushed, every test and the [desktop check](#desktop-check) passed on the last fix, and it waits for approval to be merged into `main`. Mandelbrot and Julia deep zoom has been in `main` since 2026-12-18.

## Which version is here?

Deep zoom came into `main` on 2026-12-18 as a fast-forward of the branch `feature/deep-zoom-perturbation`, which started from `b7bb39e`. That commit added the original brief. The branch `feature/smoother-navigation` adds nine commits on top of `main` at `4b44b36`. To check what you have, run these read-only commands at the repository root.

```powershell
git status --short --branch --untracked-files=all
git log --oneline 4b44b36..HEAD
git ls-files -- MandelbrotGpu/DeepView.cs MandelbrotGpu/PerturbationOrbit.cs MandelbrotGpu/KeyboardLayout.cs MandelbrotGpu.Tests/DeepZoomTests.cs
```

On the branch, expect **four paths** from the last command. On `main` before the merge, `KeyboardLayout.cs` is missing. If more is missing, update your copy before resuming.

## Verified baseline

- On 2026-12-20 a clean clone of `e278372` built in Release without warnings, and every test passed with none skipped: 52 core and 41 GPU tests on an RTX 4060 with driver 621.47.
- On 2026-12-17 and 2026-12-18 a clean clone built every code commit of the deep zoom branch in Release without warnings, and every test passed with none skipped. For `00fe57f` that was 46 core and 37 GPU tests.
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

The new kernel's images match the old one's. Between 0.04% and 0.12% of the pixels differ by more than 0.01. They are chaotic points, and both kernels are equally far from a 170-bit CPU reference there. Up to `1e150×` every pixel agrees within one millionth. While a navigation key was held, the app showed 11 to 26 pictures per second at `1e13×` and 5 to 9 at `1e16×` and `1e20×`. Computing a new reference orbit for every step dominated there until [the branch reused it](#navigation-at-deep-zoom).

In `00fe57f` a preview waits longer in views where the escapes spread widely. At `1.5e11×` the share of unfinished pixels in the preview fell from 60% to 5%, and the preview took a few tens of milliseconds longer. Other timings stayed within the variation between runs.

The evidence is in `V:\runs\dot-net-and-gpu-mandelbrot\deep-zoom-fixes--m6tz` on the original machine. Start with `summary.md`. Another program kept up to ten of the twelve processor cores busy during the measurements, so frame times vary.

## Navigation at deep zoom

On the branch, navigation keeps the reference orbit while the view stays near it, see [Reuse](../MandelbrotGpu/ARCHITECTURE.md#perturbation-for-mandelbrot-and-julia). Measured on 2026-12-20 with the archived probe, holding a key for three seconds in a hidden 60 Hz window and alternating the builds. The values are medians or ranges of the runs. Before is `97639d6` and after is `809fcda`.

| View and key | Before | After |
| --- | --- | --- |
| `1e20×`, `D` | 10.0 pictures/s | 14.3 pictures/s |
| `1e20×`, keypad `+` | 6.3 pictures/s | 14.7 pictures/s |
| `1e28×`, `D` | 4.0 to 4.7 pictures/s | 5.0 to 6.3 pictures/s |
| `1e28×`, keypad `+` | 2.3 to 2.7 pictures/s | 5.0 pictures/s |

At `1e20×` the slowest tenth of the frames fell from 12 to 16 ms to 10.4 ms. The finished image after release still takes 2.5 to 3.7 s at `1e20×` and 5.5 to 7.2 s at `1e28×`. In the tests, reused and new orbits give identical images for Mandelbrot and Julia at `1e20×` and `1e170×`. The evidence is in `V:\runs\dot-net-and-gpu-mandelbrot\orbit-reuse--r7qe` on the original machine. The virtual machine kept about nine of the twelve cores busy.

## Desktop check

On 2026-12-20 every row of the [desktop check](TESTING.md#desktop-check) passed on the published build of `2e2d786`, whose code equals `e278372`: 93 of 93 sub-checks in rows 1 to 7, 21 of 21 after a restart, 10 of 10 for the terrain picks and 12 of 12 for zooming past `1e13×`. Holding `D` for 250 ms moved the 2D view 0.169 view units, close to the 0.18 of the runs before the branch. The script was updated for the corrected orientation and for the slower, correct navigation speed: each terrain pick now starts from the same base view.

Earlier that day the same rows ran on the code of `809fcda`, and 183 of 184 sub-checks passed. The table describes those runs. The failure was the navigation speed, fixed in `e278372`.

| Area | Result |
| --- | --- |
| Rows without double-clicks, after a restart, and zooming past `1e13×` | 24 of 24, 21 of 21 and 12 of 12. |
| Keyboard | Swedish `+` zoomed in, `-` zoomed out and the acute accent key did nothing. The numeric keypad worked as before. |
| Orientation | The image analysis matched a panned 2D view to CPU values at the corrected positions. It failed with the old, mirrored mapping. |
| Double-clicks and terrain picks | The 2D pick selected (-0.421312, 0.296721) view units against (-0.421311, 0.296721) expected from the pointer. The 3D pick lay on the pointer ray. The three terrain picks landed 0.0002 to 0.0003 world units from an independent calculation. Bookmark round trips restored identical images. |
| Held `D` in 2D, the failure | 250 ms moved the view 1.0244 view units, against 0.18 to 0.40 in earlier runs. See [navigation speed](#found-during-the-check). |

One run blocked the render thread for 20 s during the heavy render before `Esc`, while the virtual machine was busy. Four repeated runs, two of them on `main`, did not show it. The evidence is in `V:\runs\dot-net-and-gpu-mandelbrot\desktop-check--w5ny` and `desktop-check--j6rb` on the original machine.

On 2026-12-18 every row of the [desktop check](TESTING.md#desktop-check) passed on the published build of `49c6874`, 131 of 131 sub-checks. Its code equals `00fe57f`. It ran on the same RTX 4060 with OpenGL 4.3 and Windows 11, on a 3440 × 1440 display at 100% scaling with a second display connected. The main window's client area was 1281 × 1281. A script operated the app's real windows, so nobody has judged how the controls feel.

| Area | Result |
| --- | --- |
| Side panels, preset `6`, `M`, `N` and `U` | Status and settings agreed after each render. A mouse click on `Auto Iter` turned it on and the next one turned it off. |
| Rapid pan and zoom with `G`, `O` and `Space` | Settled images equaled a forced recompute in 2D and 3D, near `5e6×` and `1e46×`. |
| `F9` example | `1e+45x`, `AUTO: Perturbation`, detail at the boundary and rounded center labels. |
| Zooming past `1e13×`, a new row | The window never turned black, and beyond `1e12×` at least 85% of it was lit. Every capture while the key was held showed a preview. The three darkest previews, 24% to 30% lit, show a small copy of the set. The finished images of those views are just as dark. |
| Picking and bookmarks | Double-clicks in 2D, in 3D and on the 3D terrain selected the expected points. The terrain picks landed 0.0001 to 0.0018 world units from an independent calculation. `B`, `R` and `F9` restored the exact center, zoom and camera with an identical image. A bookmark also survived a restart of the app. |
| `F12` and `Shift+F12` | The PNG files opened and the JSON files matched the latest bookmark. |
| Fallback labels | Basic coloring with Orbit Trap. FP64 fallback with Burning Ship. |
| `Esc` during a heavy render | Exit code 0 with FP64 and with perturbation, logged as `CleanExit (Cancelled)`. |

An earlier run that night, on `40ec0e9`, found a preview at `1.5e11×` that was 26% lit while the finished image was 91% lit. `00fe57f` fixes it. The evidence is in `V:\runs\dot-net-and-gpu-mandelbrot\desktop-check--k8vt` on the original machine. The earlier runs and failed attempts are in `desktop-check--q2wn` and `desktop-check--eihp` beside it. Start with `summary.md` in each.

## Found during the check

The first two are fixed in `852fb51`. The next three were already in `b7bb39e`. The branch fixes the mirrored view and the keyboard, and the settings panel findings remain open. The last one came with the branch and is fixed on it.

- **Freeze on first use** — The first perturbation shader took about a second to compile while the window stopped responding. The new kernel compiles in about 20 ms. Beyond `3e150×` the slower kernel still takes about 0.7 seconds the first time.
- **Slow at high iteration counts** — See the [timings](#deep-zoom-timings).
- **Mirrored view** — Fixed in `0789883`. The positive real axis pointed left in 2D and in the default 3D view. Bookmarks are now version 2, and older ones load mirrored so they show the same scene the right way round.
- **Swedish keyboard** — Fixed in `ce60529`. In the main window, `+` zoomed out and `-` did nothing. The zoom keys now follow the active keyboard layout.
- **Settings panel** — `Auto Iter` ignored the Windows automation interface that screen readers use. The other check boxes are connected the same way. The labels `Adaptive Res (O)` and `Switch 2D (Space)` are cut off.
- **Navigation speed** — Fixed in `e278372`. Every frame counted as at least 8 ms of key movement. With VSync off, the cheaper navigation frames on the branch took about 1.5 ms, so a held key moved the view over five times too far. Only the first frame of a key press keeps the minimum now, so a quick tap is still visible.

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

- **A log write for every render** — Fixed in `5650ef3`. The app wrote `last-dispatch.log` whenever a heavy render started, which meant every frame while navigating. In a trace of 288 frames on the busy test machine, a write took 19 ms on average and up to 690 ms. Navigation now writes it once and again when a render has lasted half a second.

## Next action

Merge `feature/smoother-navigation` into `main` once the owner approves. After that, the [settings panel](#found-during-the-check) findings are the next open problem.

AMD and Intel drivers, a live tagged release, other window sizes and display scaling, and hands-on use remain unverified. [Further work](ROADMAP.md) is optional.
