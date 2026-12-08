# Implementation log

Record each task's implementation, acceptance evidence, modified files, architectural decisions, risks and commit here. See `docs/VERIFICATION_REPORT.md` for command results.

## DEV-001 — Initialize solution and repository

- Implemented seven .NET 10 project shells and references in `src/`, `DevMop.sln`, and README guidance.
- Acceptance: solution build passed. Failure/cancellation behavior was inapplicable because no runtime operations existed. No mutation or deletion capability was introduced.
- Commit: `efdb35c` (shared with DEV-002).
- Risk: hosts remain library shells until their assigned tasks.

## DEV-002 — Central packages and CI

- Implemented `Directory.Build.props`, `Directory.Packages.props`, `global.json`, `.github/workflows/ci.yml`, and README guidance.
- Acceptance: local restore/build passed; GitHub Windows CI run `48104991006` succeeded on commit `efdb35c`. The initial solution had no tests; the CI test command did not establish test coverage.
- Decision: central package management is enabled without runtime dependencies; SDK 10.0.400 uses patch roll forward.
- Commit: `efdb35c`.
- Risk: CI must be rechecked as test projects and runtime features are added.

## DEV-003 — Domain models

- Implemented requested entities, enums and value objects in `src/DevMop.Domain/`, plus `tests/DevMop.Domain.Tests/`; updated the solution, central test package versions, README and backlog status.
- Acceptance: negative sizes, unknown allocated size, state transitions, plan immutability, exact approval binding, blocked safety precedence, classification/recoverability independence and credential-bearing repository URLs are covered by 16 passing tests.
- Decision: domain records metadata and state, while filesystem authorization, hash calculation, execution, and HTTP verification remain assigned to later tasks. Approval stores an externally supplied plan hash; it does not compute one.
- Commit: `fe71dbb`.
- Risks: immutable source revision and path safety require later verification; no runtime filesystem behavior exists yet.

## DEV-004 — Application and provider contracts

- Implemented read-only discovery, filesystem, safety, persistence and recovery ports under `src/DevMop.Application/Contracts/`; added `tests/DevMop.Application.Tests/` and a solution entry; updated backlog and tracking docs.
- Acceptance: discovery providers receive only a bounded read-only filesystem port and proposal types. Contract tests assert that provider methods expose no plan or executor and carry cancellation tokens. Typed outcomes represent routine failures. No filesystem mutation capability was introduced.
- Verification: restore and build passed; 20 tests executed, 20 passed, 0 failed. `git diff --check` passed. The first test attempt failed because the reflection test included a property accessor; it was corrected and the complete suite rerun.
- Decision: provider proposals omit safety disposition; a separate `ISafetyEvaluator` produces the assessment. Persistence and recovery interfaces are separate from discovery.
- Commit: `feat(DEV-004)` (see Git history).
- Risks: these are contracts only. Adapters must enforce read bounds, redaction, cancellation, journaling and durable writes in their assigned tasks.

## DEV-005 — Test sandbox and architecture tests

- Implemented `tests/DevMop.Testing/TempSandbox.cs`, its project, `tests/DevMop.Architecture.Tests/` and solution entries.
- Acceptance: fixture helpers reject absolute and escaping paths, create files only beneath a unique temporary root, and clean up without recursive traversal through reparse points. An isolation test confirms one fixture's cleanup leaves another fixture intact. Architecture tests assert the seven production project reference boundaries and keep Domain free of package references.
- Verification: restore and build passed; 23 tests executed, 23 passed, 0 failed; `git diff --check` passed.
- Decision: fixture cleanup removes links as leaf entries and fails closed if the sandbox root itself becomes a reparse point.
- Commit: `test(DEV-005)` (see Git history).
- Risk: the fixture helper is intended for deterministic tests; it does not promise safety against a privileged process racing to replace paths during cleanup.

## DEV-006 — Logging and settings

- Implemented shared settings and event log contracts in `src/DevMop.Application/Contracts/SettingsContracts.cs`, local app data path, JSON settings store and structured event log in `src/DevMop.Infrastructure/LocalData/`, and isolated `tests/DevMop.Infrastructure.Tests/`.
- Acceptance: log records accept only fixed event/error codes and UTC timestamps, with no free-form path, exception, token or message. A fixture path containing a token-like string is absent from log content. Settings use the local app data directory by default and support atomic replacement. Corrupt input returns a typed failure; cancellation propagates.
- Verification: restore and build passed; 30 tests executed, 30 passed, 0 failed; `git diff --check` passed.
- Decision: avoid a logging package and free-form message APIs at this stage. Tests inject a temporary directory and never write to real app data.
- Commit: `feat(DEV-006)` (see Git history).
- Risk: logging and settings are not yet wired into the desktop or CLI hosts; cross-process log contention returns a typed IO failure.

## E0 foundation review

- All six E0 tasks are marked done after local verification. The complete solution builds with 0 warnings/errors and 30 tests pass.
- The architecture test confirms Domain has no package references and production project references follow the defined layers. No scan or destructive runtime capability exists yet.
- Windows CI for the E0 checkpoint passed in run `48128035339` with 30 executed tests.

## DEV-007 — Platform filesystem abstraction

- Implemented `src/DevMop.Platform/Windows/WindowsFileSystemReader.cs`, `tests/DevMop.Platform.Tests/` and a solution entry.
- Acceptance: Windows handle metadata exposes file identity, timestamps, logical size, unknown allocated size, directory kind and reparse flags. Missing paths and sharing violations return typed errors. Text reads are bounded to at most 1 MiB, use a handle opened without following the final reparse point, and support cancellation. Enumeration yields immediate children and per-entry outcomes.
- Verification: restore and build passed with 0 warnings/errors; 36 tests executed, 36 passed, 0 failed; `git diff --check` passed. The first test run found a synchronous-handle/asynchronous-stream mismatch and a weak sharing test; both were corrected and the complete suite rerun.
- Decision: Windows file index plus volume serial is the metadata identity; allocated size remains unknown until DEV-011. Non-Windows execution returns `Unsupported` rather than inventing identity.
- Commit: `feat(DEV-007)` (see Git history).
- Risks: ancestor link and time-of-check/time-of-use enforcement belong to DEV-023 and later safety revalidation. This adapter is read-only and does not authorize deletion.

## DEV-008 — Safe recursive enumerator

- Implemented `src/DevMop.Application/Discovery/SafeDirectoryWalker.cs` and `tests/DevMop.Platform.Tests/SafeDirectoryWalkerTests.cs`, including a Windows junction fixture helper used only inside isolated temporary directories.
- Acceptance: streamed entries are checked for root containment, final reparse points, repeated directory identities, invalid kinds, and a second metadata read before descent. Traversal is sequential with configurable depth and directory-count limits and propagates cancellation. An actual junction pointing to a separate fixture is skipped; cleanup leaves the target fixture intact.
- Verification: restore and build passed with 0 warnings/errors; 41 tests executed, 41 passed, 0 failed; `git diff --check` passed.
- Decision: traversal emits typed warning records for uncertainty instead of aborting the entire scan or treating unknown entries as safe. These scan checks do not authorize deletion.
- Commit: `feat(DEV-008)` (see Git history).
- Risks: malicious concurrent replacement between read-only checks remains possible; DEV-023 and execution-time safety tasks must fail closed before mutation. Windows CI for the junction fixture is pending the next push.

## DEV-009 — Scan roots and exclusions

- Implemented canonical root selection and literal absolute-path exclusions in `src/DevMop.Application/Discovery/ScanRootResolver.cs`; connected exclusion filtering to `SafeDirectoryWalker`; added six isolated tests in `tests/DevMop.Platform.Tests/ScanRootResolverTests.cs`.
- Acceptance: overlapping roots collapse to one scan, while similarly prefixed sibling paths remain separate. Scan exclusions skip descendants before walker descent. Wildcard exclusions are rejected and junction roots fail closed. Cancellation is covered.
- Verification: restore/build passed with 0 warnings/errors; 47 tests executed, 47 passed, 0 failed; `git diff --check` passed.
- Decision: exclusions are canonical literal absolute paths; wildcard semantics are deferred until specified. Scan roots are checked for reparse ancestors using the read-only filesystem port. This scan policy does not authorize cleanup.
- Commit: `feat(DEV-009)` (see Git history).
- Risks: races after root validation remain possible; safety evaluation and execution-time revalidation are required before mutation.

## DEV-010 — Project and workspace discovery

- Implemented `src/DevMop.Application/Discovery/ProjectDiscovery.cs` and four isolated tests in `tests/DevMop.Platform.Tests/ProjectDiscoveryTests.cs`.
- Acceptance: a mixed fixture yields two Git workspaces, three projects and four technology detections, including a nested Git workspace. Manifests inside dependency and generated-output directories do not create projects. Missing roots yield typed warnings; cancellation propagates.
- Verification: restore/build passed with 0 warnings/errors; 51 tests executed, 51 passed, 0 failed; `git diff --check` passed.
- Decision: detect projects from explicit manifest filenames and group each under its nearest Git marker, falling back to its scan root. Discovery is read-only; it does not infer cleanup eligibility. Dependencies and generated-output directories are pruned during discovery.
- Commit: `feat(DEV-010)` (see Git history).
- Risks: generic directory names such as `build`, `bin`, `obj` are pruned even if a user stores a distinct project within them. Worktree `.git` files are treated as workspace markers without reading their contents. Scope and marker policy may need refinement as provider integrations arrive.
