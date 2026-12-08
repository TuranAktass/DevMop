# Architecture

Proposed .NET 10, Avalonia MVVM, SQLite/EF Core, System.CommandLine, xUnit, GitHub Actions Windows. Package versions require compatibility verification. Modular monolith; no HTTP service.

```text
src/DevMop.Domain/
src/DevMop.Application/
src/DevMop.Infrastructure/
src/DevMop.Providers/
src/DevMop.Platform/
src/DevMop.Desktop/
src/DevMop.Cli/
tests/ (domain, application, provider, infrastructure, integration, security, architecture)
benchmarks/
fixtures/
docs/
tasks/
```

Domain has no infrastructure dependencies. Application defines ports; adapters implement them; hosts compose. Central streaming traversal feeds provider registry and storage aggregation; providers do not mutate. Track ScanRoot, Workspace, Project, ProjectTechnology, ScanSession, ArtifactCandidate, StorageSnapshot, CleanupPlan/Item, OperationExecution/ItemResult, RecoveryManifest/Artifact, ExclusionRule and LifecycleOperation. Store summaries rather than every file; local app data excluded. SQLite journal precedes each mutation; reconcile crashes conservatively. Cross-process mutation lock. Logical sizes, allocated sizes and physical reclamation are distinct.
