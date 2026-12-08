# DevMop

Clean your workspace. Reclaim your space.

Open-source, local-first developer storage management. Windows-first desktop and CLI. The .NET 10 solution now contains the seven architectural project shells; executable hosts and application behavior are future tasks.

The repository pins a .NET 10 SDK feature band in `global.json`. Build from the repository root with `dotnet restore DevMop.sln` and `dotnet build DevMop.sln --no-restore`. Shared compiler settings live in `Directory.Build.props`; package versions live in `Directory.Packages.props`. Windows CI runs restore, build, and test. Domain invariant tests live in `tests/DevMop.Domain.Tests`; run `dotnet test DevMop.sln --no-build` after building. Domain objects carry metadata and state only; filesystem authorization and mutation remain outside this layer.

See [PRD](docs/PRD.md), [architecture](docs/ARCHITECTURE.md), [safety](docs/SAFETY_MODEL.md) and [75 tasks](tasks/README.md). Proposed license: MIT. Start with DEV-001 and follow dependencies.
