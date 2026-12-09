# DevMop

DevMop is a local-first Windows desktop app and CLI for inspecting developer storage, reviewing cleanup and recovering verified model files.

## Try it on Windows

Use the x64 installer with a new local installation folder, or extract the portable ZIP. Open `Desktop\DevMop.Desktop.exe`. The package includes the .NET runtime. The CLI is at `Cli\DevMop.Cli.exe`.

1. Add a project folder under **Roots** and scan it.
2. Open **Projects** to inspect measured storage and the evidence for each cleanup candidate.
3. Select the items you want to remove, review the exact paths and approve the plan. **History** records confirmed results and issues.

**Global Caches** and **Large Files** show storage outside individual projects. Cache cleanup in the CLI requires a dedicated plan for a selected child. Shared and model caches remain report-only. A Recycle Bin operation can leave physical space allocated until the bin is emptied.

Use **Recovery** to discover a model source or enter one, verify its revision and SHA-256, and export a restore script. Use **Lifecycle** to hibernate approved build outputs or a verified model. Wake Up can restore a verified model after review. Build outputs use a manual recipe that identifies the package manager, lockfiles and toolchain.

## CLI quick start

```powershell
& .\Cli\DevMop.Cli.exe scan --root D:\Projects --json
& .\Cli\DevMop.Cli.exe projects list --root D:\Projects
& .\Cli\DevMop.Cli.exe large-files list --root D:\Projects --min-size 500MiB
```

See the [CLI reference](docs/CLI_SPEC.md), [recovery guide](docs/RECOVERY_SPEC.md), [safety model](docs/SAFETY_MODEL.md) and [known limitations](docs/KNOWN_ISSUES.md).

## Build and contribute

Use the .NET SDK in [global.json](global.json) and run these commands from the repository root on Windows.

```powershell
dotnet restore DevMop.sln
dotnet build DevMop.sln --no-restore
dotnet test DevMop.sln --no-build --no-restore
dotnet test DevMop.sln --no-build --no-restore --filter Category=Security
```

Use isolated fixtures for filesystem tests. See the [provider guide](docs/PROVIDER_SPEC.md), [test strategy](docs/TEST_STRATEGY.md) and [architecture](docs/ARCHITECTURE.md).

Run `./packaging/Publish-Windows.ps1 -OutputDirectory ./artifacts/local-windows` to build the self-contained applications. Use a new output folder for each publish. The tagged Windows workflow builds the installer, portable ZIP and `SHA256SUMS.txt` and smoke-tests the packages.
