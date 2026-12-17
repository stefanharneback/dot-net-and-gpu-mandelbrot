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

## Commit and push

The owner has approved commits and pushes in advance within these limits. Do them without asking when the conditions are met. The current task's instructions take precedence, such as a read-only request.

**Commit** when a requested change is finished and its relevant checks pass.

- Work on a branch. If you are on `main`, create one named after its purpose, such as `fix/bookmark-loss`.
- Give each commit one purpose and follow the [commit conventions](CONTRIBUTING.md#commits-and-handoffs). Stage the files by name. Leave changes that you did not make, and mention them in your report.
- When a change makes [STATUS.md](docs/STATUS.md) untrue, correct it on the same branch.

**Push** the branch when the task is finished, everything that belongs to it is committed and the [full suite](docs/TESTING.md#build-and-test) passes on the pushed revision. A change to documentation alone needs only its own checks.

- The repository is public. Read the outgoing commits first and look for secrets, personal data and generated files.
- Fetch before you push. If the remote branch has commits that you lack, stop and report it.
- Report the branch, the commits and any known problem.

**Ask first** before you push to `main`, push a tag, force a push, change commits that are already pushed, delete a remote branch, merge, or open a pull request. A push to `main` starts the CI workflow, and a `v*` tag publishes a release.
