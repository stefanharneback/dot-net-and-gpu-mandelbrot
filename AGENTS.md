# GPU Fractal 3D Explorer

Shared project instructions for Codex, Claude Code and other contributors. Keep client entry files as references to this file.

## Start with the requested task

- For a handoff, read [current status](docs/STATUS.md) and check `git status --short --branch` and `git log -1 --oneline`. Include untracked source files in your assessment. Preserve unrelated work.
- Use the [file map](docs/INDEX.md#file-map) to open only the relevant code and tests. The roadmap contains proposals. Archived briefs record past decisions. Neither assigns work.
- Keep code, identifiers, technical comments and repository docs in English. Use the user's language in conversation. Respect the current session's read-only, storage and approval instructions.

## Protect these behaviors

- Use the render thread for OpenGL and app state. Queue WPF actions through `MandelbrotApp.EnqueueUiAction`. Read status from `HudSnapshot`.
- Keep compute barriers uniform for every invocation, including tile edges. Bind every active storage block. Publish matching height data and bounds together. Reuse resources only after their fences signal. Respect [compute limits](MandelbrotGpu/ComputeResourceLimiter.cs).
- Keep exact view data through navigation, picking, bookmarks and capture. Preserve old bookmarks, enum values and explicit [precision fallbacks](MandelbrotGpu/ARCHITECTURE.md#perturbation-for-mandelbrot-and-julia).

## Verify and hand off

Run relevant [checks](docs/TESTING.md) on Windows with .NET 10. Report skipped GPU coverage separately. Keep generated files out of Git per [CONTRIBUTING.md](CONTRIBUTING.md).

For a requested handoff, update [STATUS.md](docs/STATUS.md) with the revision or working tree, evidence, remaining gaps and one next action. For read-only work, report in chat. When delegating to a client without the user's shared instructions, include the applicable storage policy in the task.
