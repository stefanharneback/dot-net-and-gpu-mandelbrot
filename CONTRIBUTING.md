# Contributing to GPU Fractal 3D Explorer

Use Windows, the .NET 10 SDK and the PowerShell commands in [Testing](docs/TESTING.md). The app uses Windows Presentation Foundation (WPF), Silk.NET and OpenGL 4.3. See [requirements](README.md#requirements) for hardware support.

## Before editing

- Check the [current handoff](docs/STATUS.md) when continuing a task. Find the relevant implementation and test classes in the [file map](docs/INDEX.md#file-map).
- Define the expected behavior and verification before changing a public interface or saved format. Keep older bookmarks and existing controls working.
- Keep shared agent instructions in [AGENTS.md](AGENTS.md). [CLAUDE.md](CLAUDE.md) imports them. Keep machine-specific paths, credentials and client preferences out of project instructions.

## Verification by change

| Change | Checks |
| --- | --- |
| Documentation | [Check links, anchors, commands and whitespace](docs/TESTING.md#documentation-checks). |
| Domain logic, navigation or bookmarks | Run matching [focused checks](docs/TESTING.md#focused-checks), including legacy and exact round trips where relevant. |
| Controls or rendering | Verify both Windows panels and the [interactive app](docs/TESTING.md#desktop-check) in 2D and 3D. Update the [controls](README.md#controls) for shortcut changes. |
| Compute or shader code | Follow the GPU checklist below. Compare [matched runs](docs/TESTING.md#performance-comparison) for performance changes. |
| Publishing | Check [distribution](DISTRIBUTION.md) and the [release workflow](.github/workflows/release.yml). |

## GPU and shader checklist

1. Build Release and run the [full suite](docs/TESTING.md#build-and-test) with a hardware context. Verify the GPU tests actually ran. Record any gaps.
2. Check [shader invariants](MandelbrotGpu.Tests/ShaderInvariantTests.cs) and [hardware behavior](MandelbrotGpu.Tests/GpuHardwareTests.cs) for changed paths. Include partial tiles, split passes, previews, cancellation and memory accounting where applicable.
3. For `DeepView`, `PerturbationOrbit`, `PerturbationShader` or precision selection, include [DeepZoomTests](MandelbrotGpu.Tests/DeepZoomTests.cs). Check unsupported families and auxiliary effects against the [documented fallback](MandelbrotGpu/ARCHITECTURE.md#perturbation-for-mandelbrot-and-julia).
4. Perform the [desktop check](docs/TESTING.md#desktop-check) for shader, renderer and application changes. Record the device, driver and observed result.

## Commits and handoffs

Use focused commits with an English Conventional Commit prefix such as `feat`, `fix`, `perf`, `test`, `docs` or `chore`. Follow [.editorconfig](.editorconfig) and [.gitattributes](.gitattributes) for encoding and line endings.

Keep logs, raw benchmark data, captures, `bookmarks.json`, `bin/`, `obj/`, `TestResults/` and `release-staging/` out of Git. Check untracked files for new source and tests before sharing a revision.

For a requested handoff, update [STATUS.md](docs/STATUS.md). Link detailed evidence separately. Put proposals in the [roadmap](docs/ROADMAP.md) and completed plans in the [archive](docs/archive/). Update the [index](docs/INDEX.md) when document paths change.
