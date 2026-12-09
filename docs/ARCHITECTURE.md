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

Discovery v2 uses a single bounded scan walk for exact global storage and compact folder observations. Application discovery providers interpret bounded static manifest evidence. The graph then projects the existing `Project` identity into `LogicalProject`, with components, working copies and links. SQLite schema 7 stores discovery-only modes and corrections alongside existing state. See [Discovery v2](DISCOVERY_V2_SPEC.md) and [ADR-015](adr/ADR-015.md).

The product score path resides in Infrastructure and consumes only versioned feature vectors. ML.NET and native training libraries are confined to `tools/DevMop.Training`. [Intelligence architecture](intelligence/ARCHITECTURE.md)
