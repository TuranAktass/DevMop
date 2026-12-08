# Implementation backlog

75 tasks. Follow dependencies, not numeric order. Current task state is tracked in `backlog.json`; the checkboxes below are an index, not status evidence.

## E0-Foundation

- [ ] [DEV-001 — Initialize solution and repository](E0-Foundation/DEV-001.md)
- [ ] [DEV-002 — Configure central packages and CI](E0-Foundation/DEV-002.md)
- [ ] [DEV-003 — Implement domain models](E0-Foundation/DEV-003.md)
- [ ] [DEV-004 — Define application and provider contracts](E0-Foundation/DEV-004.md)
- [ ] [DEV-005 — Implement test sandbox and architecture tests](E0-Foundation/DEV-005.md)
- [ ] [DEV-006 — Configure logging and settings](E0-Foundation/DEV-006.md)

## E1-Discovery

- [ ] [DEV-007 — Implement platform filesystem abstraction](E1-Discovery/DEV-007.md)
- [ ] [DEV-008 — Implement safe recursive enumerator](E1-Discovery/DEV-008.md)
- [ ] [DEV-009 — Implement scan roots and exclusions](E1-Discovery/DEV-009.md)
- [ ] [DEV-010 — Implement project and workspace discovery](E1-Discovery/DEV-010.md)
- [ ] [DEV-011 — Implement storage size aggregation](E1-Discovery/DEV-011.md)
- [ ] [DEV-012 — Implement provider registry and rules](E1-Discovery/DEV-012.md)
- [ ] [DEV-013 — Implement .NET provider](E1-Discovery/DEV-013.md)
- [ ] [DEV-014 — Implement Python provider](E1-Discovery/DEV-014.md)
- [ ] [DEV-015 — Implement Node and Next providers](E1-Discovery/DEV-015.md)
- [ ] [DEV-016 — Implement Flutter provider](E1-Discovery/DEV-016.md)
- [ ] [DEV-017 — Implement Maven and Gradle providers](E1-Discovery/DEV-017.md)
- [ ] [DEV-018 — Implement scan progress and cancellation](E1-Discovery/DEV-018.md)
- [ ] [DEV-019 — Implement CLI scanner](E1-Discovery/DEV-019.md)

## E2-Safety

- [ ] [DEV-020 — Implement path boundary validation](E2-Safety/DEV-020.md)
- [ ] [DEV-021 — Implement Git protection](E2-Safety/DEV-021.md)
- [ ] [DEV-022 — Implement descendant and exclusion rules](E2-Safety/DEV-022.md)
- [ ] [DEV-023 — Implement identity and reparse checks](E2-Safety/DEV-023.md)
- [ ] [DEV-024 — Implement central safety evaluator](E2-Safety/DEV-024.md)
- [ ] [DEV-025 — Implement immutable cleanup plans](E2-Safety/DEV-025.md)
- [ ] [DEV-026 — Implement approval and revalidation](E2-Safety/DEV-026.md)
- [ ] [DEV-027 — Implement cross-process operation lock](E2-Safety/DEV-027.md)
- [ ] [DEV-028 — Implement execution journal](E2-Safety/DEV-028.md)
- [ ] [DEV-029 — Implement permanent deletion executor](E2-Safety/DEV-029.md)
- [ ] [DEV-030 — Implement Recycle Bin adapter](E2-Safety/DEV-030.md)
- [ ] [DEV-031 — Implement cleanup CLI](E2-Safety/DEV-031.md)
- [ ] [DEV-032 — Implement security regression suite](E2-Safety/DEV-032.md)

## E3-Cache

- [ ] [DEV-033 — Implement global cache contracts](E3-Cache/DEV-033.md)
- [ ] [DEV-034 — Implement NuGet cache provider](E3-Cache/DEV-034.md)
- [ ] [DEV-035 — Implement pip cache provider](E3-Cache/DEV-035.md)
- [ ] [DEV-036 — Implement npm and pnpm providers](E3-Cache/DEV-036.md)
- [ ] [DEV-037 — Implement Maven and Gradle cache providers](E3-Cache/DEV-037.md)
- [ ] [DEV-038 — Implement Flutter Pub cache provider](E3-Cache/DEV-038.md)
- [ ] [DEV-039 — Implement HF and PyTorch cache discovery](E3-Cache/DEV-039.md)
- [ ] [DEV-040 — Implement large file classifier](E3-Cache/DEV-040.md)
- [ ] [DEV-041 — Implement cache and large-file CLI](E3-Cache/DEV-041.md)
- [ ] [DEV-042 — Implement allowlisted process runner](E3-Cache/DEV-042.md)

## E4-Desktop

- [ ] [DEV-043 — Implement SQLite persistence and migrations](E4-Desktop/DEV-043.md)
- [ ] [DEV-044 — Implement snapshots and history](E4-Desktop/DEV-044.md)
- [ ] [DEV-045 — Initialize Avalonia and MVVM](E4-Desktop/DEV-045.md)
- [ ] [DEV-046 — Implement dashboard and roots UI](E4-Desktop/DEV-046.md)
- [ ] [DEV-047 — Implement projects and detail UI](E4-Desktop/DEV-047.md)
- [ ] [DEV-048 — Implement cleanup review UI](E4-Desktop/DEV-048.md)
- [ ] [DEV-049 — Implement execution progress UI](E4-Desktop/DEV-049.md)
- [ ] [DEV-050 — Implement cache and large-file UI](E4-Desktop/DEV-050.md)
- [ ] [DEV-051 — Implement settings and exclusions UI](E4-Desktop/DEV-051.md)
- [ ] [DEV-052 — Implement history UI](E4-Desktop/DEV-052.md)
- [ ] [DEV-053 — Complete MVP integration and packaging](E4-Desktop/DEV-053.md)

## E5-Recovery

- [ ] [DEV-054 — Implement recovery manifest schema](E5-Recovery/DEV-054.md)
- [ ] [DEV-055 — Implement model source discovery](E5-Recovery/DEV-055.md)
- [ ] [DEV-056 — Implement Hugging Face metadata client](E5-Recovery/DEV-056.md)
- [ ] [DEV-057 — Implement SHA256 verification](E5-Recovery/DEV-057.md)
- [ ] [DEV-058 — Implement manifest persistence](E5-Recovery/DEV-058.md)
- [ ] [DEV-059 — Implement restore script generators](E5-Recovery/DEV-059.md)
- [ ] [DEV-060 — Implement download and restore executor](E5-Recovery/DEV-060.md)
- [ ] [DEV-061 — Integrate verified model cleanup](E5-Recovery/DEV-061.md)
- [ ] [DEV-062 — Implement recovery CLI and UI](E5-Recovery/DEV-062.md)

## E6-Lifecycle

- [ ] [DEV-063 — Implement dependency restore recipes](E6-Lifecycle/DEV-063.md)
- [ ] [DEV-064 — Implement hibernate plan generator](E6-Lifecycle/DEV-064.md)
- [ ] [DEV-065 — Implement lifecycle state management](E6-Lifecycle/DEV-065.md)
- [ ] [DEV-066 — Implement wake-up orchestration](E6-Lifecycle/DEV-066.md)
- [ ] [DEV-067 — Implement lifecycle CLI](E6-Lifecycle/DEV-067.md)
- [ ] [DEV-068 — Implement lifecycle desktop UI](E6-Lifecycle/DEV-068.md)
- [ ] [DEV-069 — Implement lifecycle integration tests](E6-Lifecycle/DEV-069.md)

## E7-Release

- [ ] [DEV-070 — Benchmark scanner](E7-Release/DEV-070.md)
- [ ] [DEV-071 — Complete security and recovery regression](E7-Release/DEV-071.md)
- [ ] [DEV-072 — Prepare Windows installer and portable release](E7-Release/DEV-072.md)
- [ ] [DEV-073 — Complete user and contributor docs](E7-Release/DEV-073.md)
- [ ] [DEV-074 — Finalize release workflow and checksums](E7-Release/DEV-074.md)
- [ ] [DEV-075 — Complete v1 acceptance review](E7-Release/DEV-075.md)
