# Distributing GPU Fractal 3D Explorer

## Run a downloaded release

1. Use 64-bit Windows 10 or 11 and an OpenGL 4.3 Core driver with `GL_MAX_VERTEX_SHADER_STORAGE_BLOCKS >= 1`.
2. If a `.sha256` file accompanies the ZIP, compare its first field with the SHA-256 hash of the downloaded archive. In PowerShell, `Get-FileHash -LiteralPath $zipPath -Algorithm SHA256` reads the file at `$zipPath`.
3. Extract the entire ZIP into a new writable folder. Keep the executable, libraries and runtime files together. Run `MandelbrotGpu.exe`. The self-contained package includes the .NET runtime.

The app writes `bookmarks.json` and `screenshots/` in its working directory. Preserve those files when upgrading. See [controls](README.md#controls) for navigation and export.

## Choose a build

Run from the repository root with the .NET 10 SDK.

| Purpose | Command or workflow | Output |
| --- | --- | --- |
| Local build for a machine with the .NET 10 Desktop Runtime | `.\build-release.cmd` | Framework-dependent app in `bin/` |
| Share a complete Windows x64 folder | PowerShell command below | Self-contained app in `MandelbrotGpu/bin/publish/` |
| Publish a versioned archive | [Release workflow](.github/workflows/release.yml) | ZIP and SHA-256 checksum |

```powershell
dotnet publish MandelbrotGpu/MandelbrotGpu.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o .\MandelbrotGpu\bin\publish
```

Use a fresh output folder to avoid mixing builds. If that path is already in use, choose a new output directory with `-o`. For a manual ZIP, include the contents of the publish folder, `README.md` and `DISTRIBUTION.md`. Exclude personal bookmarks, screenshots and logs. Verify the extracted copy launches.

## Automated packaging

The Release workflow restores, builds and tests the solution, publishes a self-contained folder, adds the two guides and uploads `MandelbrotGpu-<version>-win-x64.zip` with its `.sha256` file. A manual run on a branch uses `ci-<run number>`. The GitHub Release step runs only for a `v*` tag ref.

The [CI workflow](.github/workflows/ci.yml) publishes a framework-dependent build. See [testing](docs/TESTING.md) to check local GPU coverage before distribution.
