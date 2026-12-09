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

## DEV-011 — Storage aggregation

- Implemented `src/DevMop.Application/Discovery/StorageAggregator.cs` and five tests in `tests/DevMop.Application.Tests/StorageAggregatorTests.cs`.
- Acceptance: hard-linked paths contribute two logical names but one unique file identity and one allocated size. Unknown allocated size remains null; missing identity and traversal errors produce warnings. Overflow returns a typed error and cancellation propagates.
- Verification: restore/build passed with 0 warnings/errors; 56 tests executed, 56 passed, 0 failed; `git diff --check` passed.
- Decision: show path-based logical bytes separately from identity-deduplicated logical and allocated bytes. No reclaimable estimate is inferred from these totals, because link count and external hard links are unknown.
- Risk: Windows read-only adapter currently reports allocated size as unknown. A later metadata implementation must provide reliable allocated values before a numeric allocated total can be displayed for real scans.

## DEV-012 — Provider registry and rules

- Added `ProviderRegistry.cs` under Application discovery, reused the directory ancestor checks in `ScanRootResolver.cs`, and added isolated coverage in `ProviderRegistryTests.cs`.
- Registration rejects duplicate IDs, rules for unknown providers, and malformed paths. Resolution checks scan scope and exclusions before metadata access, rejects reparse targets and ancestors, and returns typed failures. Registration and resolution both support cancellation.
- Local build passed with 0 warnings and 0 errors. All 81 tests passed, including 25 provider registry cases.
- Rules use literal project relative paths and return read-only metadata. Ecosystem providers can adopt the registry starting with DEV-013. Boundary checks use the scan scope's lexical path comparison. Cleanup authorization still requires the central evaluator and execution time revalidation.

## DEV-013 — .NET provider

- Added `DotNetProvider.cs` in Providers and `DotNetProviderTests.cs` in the Windows filesystem test project. Project discovery now recognizes Visual Basic projects alongside C# and F#.
- The provider checks for a project file directly in the project directory. The provider and registry share `ProjectPathResolver.cs` for scoped metadata checks. Only the project's own `bin`, `obj` and `TestResults` directories produce proposals. Excluded paths and junctions are blocked. Missing outputs are skipped and cancellation propagates.
- `TestResults` has unknown recoverability. The restore recipe provides manual guidance. The proposals carry entry metadata and leave reclaim estimates unset. Custom MSBuild output paths and cleanup authorization are outside this task.
- Local restore and build passed with the NuGet audit connectivity warning `NU1900`. All 90 tests passed, including nine .NET provider cases.

## DEV-014 — Python provider

- Added `PythonProvider.cs` and isolated Windows tests in `PythonProviderTests.cs`. Project discovery now recognizes `requirements.txt` and prunes the supported Python cache directories.
- A Windows environment proposal requires bounded, valid `pyvenv.cfg` metadata and the expected launcher and package directory. The provider checks the environment fingerprint again before proposing it. An unrelated directory named `venv` does not produce a proposal. Typed failures and cancellation propagate.
- Cache proposals cover conventional directories at the project root. Nested caches and custom environment locations remain outside these rules. The provider leaves environment recoverability unknown and uses a manual restore recipe.
- Local build passed with 0 errors and the previously recorded `NU1900` warning. All 103 tests passed, including 13 Python provider cases.

## DEV-015 — Node and Next.js providers

- Added `NodeProjectReader.cs`, `NodeProvider.cs`, `NextProvider.cs` and Windows fixture coverage. Node checks a bounded JSON manifest and conventional lockfile names. Next.js needs a declared dependency plus build or export markers before proposing output directories. Project discovery skips the generated `.next` tree.
- Proposal metadata requires scan scope, exclusions and link checks. Custom output paths and incomplete builds produce no proposal. Node dependency recoverability is unknown. The providers return manual restore guidance.

## DEV-016 — Flutter provider

- Added `FlutterProvider.cs`, the pinned YamlDotNet dependency and Windows fixture coverage. Project discovery identifies generic pubspec files as Dart. Flutter output proposals require structurally valid Flutter SDK evidence in a bounded pubspec.
- The provider accepts conventional block and flow mappings, rejects aliases and excessive nesting, and uses the shared resolver for `build` and `.dart_tool`.
- DEV-015 and DEV-016 were verified together. Local build passed and all 125 tests passed, including 22 Node, Next.js and Flutter cases.

## DEV-017 — Maven and Gradle providers

- Maven verifies a bounded XML POM with DTDs disabled. Gradle recognizes project build or settings files without evaluating them. Both resolve output markers and directories against the owning project's scan scope. Nested modules are detected by central project discovery and inspected independently.
- Conventional output names alone are insufficient. Custom output paths and outputs without recognized markers are omitted. The tests cover nested modules, arbitrary directories, malformed XML, exclusions, junctions and cancellation.

## DEV-018 — Scan progress and cancellation

- Added `ScanSessionRunner.cs` for shared read-only scan orchestration. It reports phase, observation counts and typed warnings. The scan runs on a worker thread and returns completed observations when cancelled. Storage and project discovery currently use separate passes with different pruning rules.
- Local build passed and all 134 tests passed at the DEV-017/018 checkpoint. Existing direct project discovery still propagates cancellation. The scan runner fixtures cover partial results, warning delivery and cancellation before work begins.

## DEV-019 — Read-only CLI scanner

- Made the CLI executable and connected the shared scan runner and ecosystem registry. Scan, list and inspect write JSON to stdout and progress to stderr. Project IDs are stable for the same Windows path so inspect can rescan before persistence is implemented.
- The isolated CLI fixture verifies that commands leave fixture files intact. Argument failures and cancellation return documented exit codes and JSON. Local build passed and all 136 tests passed.

## DEV-020 and DEV-023 — Cleanup path and identity checks

- Added `CleanupPathBoundary.cs`, `CleanupIdentityValidator.cs` and Windows canonical metadata reads. Cleanup paths must be strict descendants of a reviewed local directory. Ambiguous syntax, network paths, volume roots and authorization roots themselves are blocked.
- Identity capture checks each ancestor before opening the next component. It checks physical path boundaries and records ancestor identities and target fingerprint for revalidation. The checks use Windows metadata handles and reject reparse points and changed identities. A future executor still needs to enforce the review on its mutation handles.
- Local build and 150 tests passed at this checkpoint. The 14 new cases include prefix collision, traversal, alternate path forms, cancellation and a real junction replacement fixture.

## DEV-021, DEV-022 and DEV-024 — Central safety checks

- Added bounded Git index reading without launching Git. The reader verifies versions 2 and 3 with a valid SHA-1 index checksum. Unsupported formats including split, sparse, worktree indirection and unknown status block cleanup. It checks tracked ancestors and descendants across enclosing repositories.
- Added literal cleanup exclusions, protected names and bounded descendant checks. Project markers beneath a candidate block the entire candidate, including dependency trees whose package manifests cannot be distinguished from protected projects under this policy.
- The central evaluator combines all blocking and report-only findings. An unknown recovery status or model candidate requires stronger evidence than a discovery proposal provides. The evaluator verifies the target identity before and after reading safety evidence.
- Local build passed and all 163 tests passed. See the [Git index format](https://git-scm.com/docs/gitformat-index).

## DEV-025, DEV-026 and DEV-027 — Plans, approval and locking

- The application freezes selected targets, ancestor identities, bounded member lists, action and a 30 minute expiry. A canonical SHA-256 digest binds review and approval. Revalidation rejects changes to targets, protected content and individual members.
- A Windows file handle with exclusive sharing serializes live mutation leases. Its test starts a second process and verifies conflict until the first process releases the handle. The state directory must exist and have a known local path.
- Local build passed with no warnings or errors. All 170 tests passed.

## DEV-028 and DEV-043 — SQLite persistence and execution journal

- Added `SqliteStore` with a versioned schema, WAL, FULL synchronous writes and a three second busy timeout. It stores roots, sessions, snapshots, domain plans, operations, item events and recovery manifests. Newer schema versions fail with a typed error.
- A running operation durably inserts each intent before its result. Reconciliation holds the mutation lock and records incomplete intents as unknown. Previously confirmed results remain available. A plan ID cannot start another operation.
- Local build passed with no warnings or errors and all 175 tests passed. Fixture tests reopen the volume state and verify migration, partial history, immutable manifest contents and conservative interruption handling.

## DEV-029 through DEV-032 — Cleanup execution, CLI and security

- The cleanup executor journals every approved member before a mutation. The Windows permanent adapter removes a single entry using a verified handle and blocks nonempty directory deletion. The tests protect unselected files, replacement files and other hard-link names.
- Recycle is a separate file-only action using the Windows Shell recycle API. There is no permanent fallback or physical reclaim estimate. Fixture tests cover dispatch and failure. Live Shell recycling still needs an isolated Windows release test.
- Cleanup CLI planning persists a review receipt and outputs targets, members, action and digest. Applying rebuilds the reviewed plan and requires its exact ID, digest and explicit approval. Security tests cover traversal, Git, identities, links, plans, locking, journaling and commands.

## DEV-033 through DEV-042 — Cache discovery and large file analysis

- Added cache discovery contracts, model and package providers, shared storage analysis and an allowlisted diagnostic process runner. Environment overrides and supported configuration or tool probes take precedence over conventional defaults. Shared and model stores remain report-only.
- Cache and large file CLI commands write JSON. Large file scans exclude known cache paths and mark all matches report-only. Cache selection requires an explicitly reviewed root before creating a proposal.
- The solution built with 0 warnings and 0 errors and all 190 tests passed. New fixtures cover custom roots, settings credentials staying out of output, shared identities, cache exclusions and process timeout. Provider roots stay unmodified. [NuGet folders](https://learn.microsoft.com/en-us/nuget/Consume-Packages/managing-the-global-packages-and-cache-folders), [pip cache](https://pip.pypa.io/en/stable/topics/caching/), [Pub cache](https://dart.dev/tools/pub/environment-variables), [Maven settings](https://maven.apache.org/settings.html), [Gradle directories](https://docs.gradle.org/current/userguide/directory_layout.html), [Hugging Face cache paths](https://huggingface.co/docs/huggingface_hub/main/en/package_reference/environment_variables), [PyTorch Hub paths](https://docs.pytorch.org/docs/stable/hub.html)

## DEV-044 through DEV-052 — Desktop and history

- Added the Avalonia desktop shell, root selection, dashboard, project details, cleanup review, progress, caches, settings and history. The desktop uses the shared scan, safety and cleanup services. Removing a scan root disables its setting.
- Windows handle metadata now provides allocated size where supported, while desktop detail views measure directory contents on demand. Cleanup requires an explicit review acknowledgment. When selection or settings change, cleanup revalidates new scope and exclusions.
- SQLite migrations retain scan summaries and record operation issue codes without storing per-file scan records. Headless UI and Windows fixtures cover navigation, scanning, blocked selections, approval invalidation, root removal and updated exclusions. All 193 tests passed.

## DEV-053 — Local Windows package verification

- The package smoke test now checks that both executables bundle .NET, scans and inspects a sample project under a path containing spaces, checks the CLI's invalid-input response and verifies native desktop startup with isolated SQLite state. It checks that the sample source and build output retain their original contents.
- The full suite exposed two lifecycle regressions. Dependency recipes now request at most 1 MiB per metadata file, matching the Windows reader's ceiling. SQLite now stores and queries the parent hibernation ID in the same format as its primary key. The lifecycle fixture verifies that a completed restore is recorded against the reviewed hibernation.
- The self-contained x64 outputs passed the expanded smoke test locally and on a clean Windows runner. The CI run also passed all 202 solution tests and all 55 security-filtered tests. [Windows CI run](https://github.com/TuranAktass/DevMop/actions/runs/48321075026)

## DEV-054 through DEV-062 — Model recovery

- Recovery validates a versioned manifest and resolves a manual or configured source to a Hugging Face commit. Local bytes must match trusted remote size and SHA-256 evidence. Access errors, invalid references and missing hashes produce typed outcomes.
- Model cleanup checks durable manifest storage before creating a plan, then repeats verification for the approved file. Restore stages downloaded bytes on the destination volume, checks size and digest and commits without replacing files.
- The CLI and desktop show model source, evidence and reviewed destinations. Both export standalone PowerShell or Python scripts. Fixed URL construction in the Python export and local drive validation in the PowerShell export. Offline fixtures cover approvals, a failed manifest write, hash mismatch and existing destinations.

## DEV-063 through DEV-069 — Project lifecycle

- Hibernate stores lockfile and toolchain evidence in the approved review, deletes eligible outputs or a verified model through the central executor, and reconciles interrupted operations.
- Wake Up restores verified models through a separate review. Regenerating build output uses manual recipes. The CLI and desktop report whether a known tool executable is visible on the local PATH and show the reviewed instructions.
- Tests cover changed lockfiles, missing tools, partial state in the desktop view model, distinct hibernation and restore approvals, a failed download, a fresh successful restore review and preservation of source bytes.

## DEV-073 — User and contributor documentation

- Updated the Windows quick start, CLI syntax, recovery guide and provider contribution instructions to match the implemented commands and safety behavior. The CLI cache cleanup command creates an independent one-child plan and rechecks the current cache scope before applying it.
