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
