# Implementation status

Source of truth for task completion: `tasks/backlog.json`. Update this page after each verified task.

As of 2026-12-09, 70 of 75 tasks are complete and 5 remain. The CLI and desktop support scanning, reviewed cleanup, recovery and project lifecycle workflows.

| Task | State | Evidence |
| --- | --- | --- |
| DEV-001 | done | Seven .NET 10 projects and solution; build passed; commit `efdb35c`. |
| DEV-002 | done | Central package/build settings, SDK pin and Windows CI; local build passed; Windows CI run `48104991006` succeeded; commit `efdb35c`. The initial CI run had no tests. |
| DEV-003 | done | Domain models and invariant suite; 16 tests passed locally and on Windows CI run `48120263317`; commit `fe71dbb`. |
| DEV-004 | done | Read-only discovery, safety, persistence and recovery ports; 20 total tests passed locally; commit `feat(DEV-004)` (see Git history). |
| DEV-005 | done | Isolated temporary fixture helper and architecture assertions; 23 total tests passed locally; commit `test(DEV-005)` (see Git history). |
| DEV-006 | done | Local settings, app data path and structured redacted logging; 30 total tests passed locally; commit `feat(DEV-006)` (see Git history). |
| DEV-007 | done | Windows read-only filesystem metadata, enumeration and identity adapter; 36 total tests passed locally; commit `feat(DEV-007)` (see Git history). |
| DEV-008 | done | Streaming, bounded safe directory walker with a Windows junction escape fixture; 41 total tests passed locally; commit `feat(DEV-008)` (see Git history). |
| DEV-009 | done | Canonical scan roots, overlap deduplication and literal exclusions; 47 total tests passed locally; commit `feat(DEV-009)` (see Git history). |
| DEV-010 | done | Git workspace and nested project discovery with dependency directory pruning; 51 total tests passed locally; commit `feat(DEV-010)` (see Git history). |
| DEV-011 | done | Logical and allocated size aggregation with identity deduplication. 56 total tests passed locally at the DEV-011 checkpoint. |
| DEV-012 | done | Immutable ecosystem provider registry and literal project path rules. 81 total tests passed locally. |
| DEV-013 | done | .NET project detection and scoped output proposals. 90 total tests passed locally. |
| DEV-014 | done | Python project detection, Windows virtual environment checks and project root cache proposals. 103 total tests passed locally. |
| DEV-015 | done | Node manifest and lockfile detection, plus confirmed Next.js output proposals. |
| DEV-016 | done | Flutter SDK detection and scoped output proposals. 125 total tests passed at the combined DEV-015/016 checkpoint. |
| DEV-017 | done | Maven and Gradle module detection with verified output markers. |
| DEV-018 | done | Scan progress and cancellation that preserves partial observations. 134 total tests passed at the combined DEV-017/018 checkpoint. |
| DEV-019 | done | Read-only CLI scan, project list and inspect. 136 total tests passed locally. |
| DEV-020 | done | Canonical path syntax, strict containment and authorized roots. |
| DEV-021 | done | Bounded Git index checks for tracked paths and enclosing repository boundaries. |
| DEV-022 | done | Protected descendant and exclusion policy. |
| DEV-023 | done | Windows handle path and identity snapshots with revalidation. 150 total tests passed at the DEV-020/023 checkpoint. |
| DEV-024 | done | Central assessor combines protection, scope, identity and recoverability findings. 163 total tests passed at the DEV-021/022/024 checkpoint. |
| DEV-025 | done | Immutable cleanup selection, action, membership, expiry and SHA-256 digest. |
| DEV-026 | done | Exact approval binding and member identity revalidation. |
| DEV-027 | done | Windows file handle lock verified against a second test process. 170 total tests passed at the DEV-025/026/027 checkpoint. |
| DEV-028 | done | Durable intents and results with conservative interrupted operation reconciliation. |
| DEV-029 | done | Permanent cleanup on held Windows handles. Unselected and replaced entries survive. |
| DEV-030 | done | Dedicated file-only Windows recycling adapter. Fixture verifies routing and unmeasured physical reclaim. Live Shell behavior is pending. |
| DEV-031 | done | Persisted plan review and explicit ID/hash approval in the CLI. |
| DEV-032 | done | Tagged Windows security fixtures for cleanup and journaling. |
| DEV-033 | done | Global cache discovery, read-only storage summaries and scoped proposal contracts. |
| DEV-034 | done | NuGet packages, HTTP and temp locations. |
| DEV-035 | done | pip cache resolution with virtual environment protection. |
| DEV-036 | done | npm cache and report-only pnpm store. |
| DEV-037 | done | Maven repository and Gradle cache separated from configuration. |
| DEV-038 | done | Pub cache overrides and platform defaults. |
| DEV-039 | done | Read-only Hugging Face and PyTorch cache discovery. |
| DEV-040 | done | Threshold-based large file reports outside known cache scopes. |
| DEV-041 | done | JSON cache list/inspect and large file CLI. |
| DEV-042 | done | Fixed process arguments, trusted local executable checks and timeout. 190 tests passed at the cache and security checkpoint. |
| DEV-043 | done | Versioned SQLite store with WAL and busy timeout. 175 tests passed at the DEV-028/043 checkpoint. |
| DEV-044 | done | Durable scan summaries, interrupted operations and typed issue history. |
| DEV-045 | done | Offline Avalonia shell and application service composition. |
| DEV-046 | done | Root management and measured storage dashboard. |
| DEV-047 | done | Project filtering, measured details and safety rationale. |
| DEV-048 | done | Exact plan review with explicit confirmation and selection invalidation. |
| DEV-049 | done | Live cleanup progress and typed outcomes. |
| DEV-050 | done | Cache inspection and report-only large file UI. |
| DEV-051 | done | Threshold and exclusion settings used on cleanup revalidation. |
| DEV-052 | done | Scan summaries, operation results and diagnostics visible after restart. 193 tests passed locally. |
| DEV-053 | done | The self-contained Windows x64 CLI and desktop passed local and clean-runner smoke testing. All 202 solution tests and all 55 security-filtered tests passed on [Windows CI](https://github.com/TuranAktass/DevMop/actions/runs/48321075026). |
| DEV-054–057 | done | Strict manifest schema, source discovery and manual references, gated-access handling, immutable commit evidence and streamed SHA-256 verification. |
| DEV-058–062 | done | Durable manifest checks, independent script exports, no-overwrite restore, separate model cleanup approval and CLI/desktop recovery review. |
| DEV-063–066 | done | Lockfile-aware recipes, bounded PATH checks, reviewed hibernation, durable status and model Wake Up. |
| DEV-067–069 | done | Lifecycle CLI and desktop review, source preservation, interrupted and failed restore reporting, and manual guidance for unavailable toolchains. |
| DEV-073 | done | Updated user, CLI, recovery and provider contribution documentation. |

The remaining tasks cover benchmark evidence, Windows release regression, installer and portable distribution, tagged artifacts and final acceptance.

Do not interpret a green test command as proof that tests executed; record counts. E0 Windows CI run `48128035339` passed with 30 executed tests. DEV-007 and DEV-008 Windows CI run `48152231787` passed with 41 executed tests.
