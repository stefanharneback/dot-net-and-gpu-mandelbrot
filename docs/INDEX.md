# Documentation index

**Taking over a session?** Read the [shared instructions](../AGENTS.md) and [current status](STATUS.md). Pick the row below that matches the request. The archive is optional.

For a small task, give the next contributor one goal, the relevant file or section, what must stay unchanged and the expected check. Changes to numeric precision, shader barriers or GPU resource lifetimes also need the relevant architecture section and hardware evidence.

| Question | Start here |
| --- | --- |
| How do I run the app or use the controls? | [Quick start](../README.md#quick-start) · [Controls](../README.md#controls) |
| What is implemented and what remains open? | [Status](STATUS.md) · [Deep zoom results](workflows/handoff-codex-perturbation.md#implementation-status) |
| What could we work on next? | [Roadmap](ROADMAP.md) |
| How do I make and verify a change? | [Contributing](../CONTRIBUTING.md) · [Testing](TESTING.md) |
| How does a frame reach the screen? | [Architecture](../MandelbrotGpu/ARCHITECTURE.md) |
| How do I produce a Windows package? | [Distribution](../DISTRIBUTION.md) |

## File map

Paths are relative to [MandelbrotGpu](../MandelbrotGpu/) and [MandelbrotGpu.Tests](../MandelbrotGpu.Tests/). Use the class or method name to narrow a test run.

| Task | Start in | First check |
| --- | --- | --- |
| Fractal presets and Julia seeds | [FractalDefinition.cs](../MandelbrotGpu/FractalDefinition.cs), [IterationPolicy.cs](../MandelbrotGpu/IterationPolicy.cs) | `CoreDomainTests`, `ComputeAndIterationTests` |
| Camera and click-to-center | [Camera.cs](../MandelbrotGpu/Camera.cs), [TerrainRayPicker.cs](../MandelbrotGpu/TerrainRayPicker.cs) | `CoreDomainTests`, `DeepZoomTests` |
| Controls and status windows | [HotkeyBindings.cs](../MandelbrotGpu/HotkeyBindings.cs), [SettingsHUD.cs](../MandelbrotGpu/SettingsHUD.cs), [StatusHUD.cs](../MandelbrotGpu/StatusHUD.cs), [MandelbrotApp.cs](../MandelbrotGpu/MandelbrotApp.cs) | `CoreDomainTests`, `UiActionQueue` |
| Precision, coordinates and orbits | [DeepView.cs](../MandelbrotGpu/DeepView.cs), [PerturbationOrbit.cs](../MandelbrotGpu/PerturbationOrbit.cs), [PerturbationShader.cs](../MandelbrotGpu/PerturbationShader.cs) | `DeepZoomTests`, `ShaderInvariantTests` |
| Compute, scheduling and memory | [MandelbrotCompute.cs](../MandelbrotGpu/MandelbrotCompute.cs), [ComputeResourceLimiter.cs](../MandelbrotGpu/ComputeResourceLimiter.cs), [Shaders.cs](../MandelbrotGpu/Shaders.cs) | `ComputeAndIterationTests`, `GpuHardwareTests` |
| Color, lighting and anti-aliasing | [VisualSettings.cs](../MandelbrotGpu/VisualSettings.cs), [ColorPalette.cs](../MandelbrotGpu/ColorPalette.cs), [HeightFieldRenderer.cs](../MandelbrotGpu/HeightFieldRenderer.cs) | `VisualUpgradeModes`, `ProgressiveIdleAA` |
| Bookmarks and export | [BookmarkStore.cs](../MandelbrotGpu/BookmarkStore.cs), [ScreenshotExporter.cs](../MandelbrotGpu/ScreenshotExporter.cs), [SupersampledCaptureTarget.cs](../MandelbrotGpu/SupersampledCaptureTarget.cs) | `CoreDomainTests`, `AppLoadsPansAndSavesAnExactBookmark`, `P4_SupersampledF12Export` |
| Timing and diagnostics | [PerformanceMetrics.cs](../MandelbrotGpu/PerformanceMetrics.cs), [AppDiagnostics.cs](../MandelbrotGpu/AppDiagnostics.cs) | `PerfProposal_MatchedBaselineBenchmark`, `R5_HeadlessDisposal` |

## Agent entry points

[Codex](https://learn.chatgpt.com/docs/agent-configuration/agents-md) uses the root [AGENTS.md](../AGENTS.md). [Claude Code](https://code.claude.com/docs/en/memory) imports the same file through [CLAUDE.md](../CLAUDE.md). In a client without automatic project instructions, open the shared file explicitly. Keep machine-specific preferences in the user's own configuration.

## Historical records

- [GPU work, performance comparisons and interactive checks](archive/gpu-compute-and-rendering-history.md)
- [Original deep zoom brief](archive/perturbation-brief.md)
- Fractal families from March 2026 — [requirements](archive/feature-requirements-fractal-sets.md), [plan](archive/plan-fractal-sets.md), [session log](archive/session-log-fractal-sets.md)
