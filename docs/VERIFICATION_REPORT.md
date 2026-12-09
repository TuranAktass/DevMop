# Verification report

## DEV-001 and DEV-002

- Local `dotnet restore DevMop.sln`: passed.
- Local `dotnet build DevMop.sln --no-restore`: passed with 0 warnings and 0 errors outside the sandbox; sandboxed parallel compilation was cancelled by the environment.
- Local `dotnet test DevMop.sln --no-build`: command passed; 0 tests existed at that stage.
- Windows GitHub Actions CI run `48104991006` for commit `efdb35c`: completed successfully. This run predates the domain test project.

## DEV-003 (2026-12-08)

- `dotnet restore DevMop.sln`: passed, 8 projects up to date. The first sandboxed package download had an unexpected EOF; the outside-sandbox restore completed.
- `dotnet build DevMop.sln --no-restore`: passed with 0 warnings and 0 errors.
- `dotnet test DevMop.sln --no-build`: 16 executed, 16 passed, 0 failed, 0 skipped.
- `git diff --check`: passed (Git printed only a line-ending conversion warning).
- Windows CI for DEV-003: run `48120263317` succeeded; logs show 16 executed, 16 passed, 0 failed.

## DEV-004 (2026-12-08)

- `dotnet restore DevMop.sln`: passed; 9 projects restored or up to date.
- `dotnet build DevMop.sln --no-restore`: passed with 0 warnings and 0 errors.
- `dotnet test DevMop.sln --no-build`: 20 executed, 20 passed, 0 failed, 0 skipped across Domain and Application test projects.
- `git diff --check`: passed.
- Windows CI: pending push of DEV-004.

## DEV-005 (2026-12-08)

- `dotnet restore DevMop.sln`: passed; 11 projects restored or up to date.
- `dotnet build DevMop.sln --no-restore`: passed with 0 warnings and 0 errors.
- `dotnet test DevMop.sln --no-build`: 23 executed, 23 passed, 0 failed, 0 skipped across three test projects.
- `git diff --check`: passed.
- Windows CI: pending next integration push.

## DEV-006 and E0 review (2026-12-08)

- `dotnet restore DevMop.sln`: passed; 12 projects restored or up to date.
- `dotnet build DevMop.sln --no-restore`: passed with 0 warnings and 0 errors.
- `dotnet test DevMop.sln --no-build`: 30 executed, 30 passed, 0 failed, 0 skipped across four test projects.
- `git diff --check`: passed.
- E0 architecture and safety review: production dependency boundaries passed architecture tests; no deletion or filesystem scanning runtime exists. Settings/logging tests use only temporary fixtures.
- Windows CI for DEV-004 through DEV-006: run `48128035339` succeeded; logs show 30 executed, 30 passed, 0 failed.

## DEV-007 (2026-12-08)

- `dotnet restore DevMop.sln`: passed; 13 projects restored or up to date.
- `dotnet build DevMop.sln --no-restore`: passed with 0 warnings and 0 errors after a nullable warning was corrected.
- `dotnet test DevMop.sln --no-build`: 36 executed, 36 passed, 0 failed, 0 skipped across five test projects.
- `git diff --check`: passed.
- Windows CI: pending next integration push.

## DEV-008 (2026-12-08)

- `dotnet restore DevMop.sln`: passed; all projects up to date.
- `dotnet build DevMop.sln --no-restore`: passed with 0 warnings and 0 errors.
- `dotnet test DevMop.sln --no-build`: 41 executed, 41 passed, 0 failed, 0 skipped across five test projects.
- `git diff --check`: passed.
- Windows junction fixture: passed locally; the walker did not enter the outside fixture, and fixture cleanup left its target intact.
- Windows CI: pending next integration push.

Filesystem integration tests use only isolated temporary fixtures; they do not touch developer projects or caches.

## DEV-009 (2026-12-08)

- `dotnet restore DevMop.sln`: passed; all projects up to date.
- `dotnet build DevMop.sln --no-restore`: passed with 0 warnings and 0 errors.
- `dotnet test DevMop.sln --no-build`: 47 executed, 47 passed, 0 failed, 0 skipped across five test projects.
- `git diff --check`: passed.
- Windows CI: pending next integration push.

## DEV-010 (2026-12-08)

- `dotnet restore DevMop.sln`: passed; all projects up to date.
- `dotnet build DevMop.sln --no-restore`: passed with 0 warnings and 0 errors.
- `dotnet test DevMop.sln --no-build`: 51 executed, 51 passed, 0 failed, 0 skipped across five test projects.
- `git diff --check`: passed.
- DEV-007/008 Windows CI run `48152231787` passed with 41 executed tests, 0 failed. DEV-009/010 CI pending next push.

## DEV-011 (2026-12-08)

- `dotnet restore DevMop.sln`: passed; all projects up to date.
- `dotnet build DevMop.sln --no-restore`: passed with 0 warnings and 0 errors.
- `dotnet test DevMop.sln --no-build`: 56 executed, 56 passed, 0 failed, 0 skipped across five test projects.
- `git diff --check`: passed.
- Windows CI: pending next integration push.

## DEV-012 (2026-12-09)

- `dotnet build DevMop.sln --no-restore --nologo -v:minimal -m:1` passed with 0 warnings and 0 errors.
- `dotnet test DevMop.sln --no-build --no-restore --nologo -v:minimal -m:1` executed 81 tests across five test projects. All 81 passed, with 0 failed and 0 skipped.
- Registry coverage includes 25 cases for validation, lookup, scope, exclusions, Windows junctions, typed failures and cancellation. Filesystem tests use isolated fixtures.
- Windows CI is pending the next integration push.

## DEV-013 (2026-12-09)

- `dotnet restore DevMop.sln --nologo -v:minimal --disable-parallel -m:1` passed. The first parallel attempt exited without output. NuGet reported `NU1900` because it could not fetch vulnerability data from its service index.
- `dotnet build DevMop.sln --no-restore --nologo -v:minimal -m:1` passed with 0 errors and the same `NU1900` warning.
- `dotnet test DevMop.sln --no-build --no-restore --nologo -v:minimal -m:1` executed 90 tests across five test projects. All 90 passed, with 0 failed and 0 skipped.
- Nine .NET provider cases cover project extensions, project boundary checks, exclusions, junctions, missing paths and cancellation. Filesystem tests use isolated fixtures.
- Windows CI is pending the next integration push.

## DEV-014 (2026-12-09)

- `dotnet build DevMop.sln --no-restore --nologo -v:minimal -m:1` passed with 0 errors. NuGet retained the previous `NU1900` vulnerability data connectivity warning.
- `dotnet test DevMop.sln --no-build --no-restore --nologo -v:minimal -m:1` executed 103 tests across five test projects. All 103 passed, with 0 failed and 0 skipped.
- Thirteen Python provider cases cover manifest detection, verified environments, unrelated and incomplete environments, malformed or oversized metadata, cache classification, scan exclusions, junctions and cancellation. Filesystem tests use isolated fixtures.
- Windows CI is pending the next integration push.

## DEV-015 and DEV-016 (2026-12-09)

- Restore retrieved YamlDotNet 18.1.1 after an outside-sandbox retry. The sandboxed attempt could not reach NuGet.
- `dotnet build DevMop.sln --no-restore --nologo -v:minimal -m:1` passed with 0 errors. Four test projects retained the NuGet vulnerability metadata connectivity warning `NU1900`.
- `dotnet test DevMop.sln --no-build --no-restore --nologo -v:minimal -m:1` executed 125 tests. All 125 passed, with 0 failed and 0 skipped. The 22 new tests cover detection, output evidence, invalid input, exclusions, links and cancellation.
- Windows CI is pending the next integration push.

## DEV-017 and DEV-018 (2026-12-09)

- Local build passed with 0 errors and four existing NuGet `NU1900` warning instances.
- The full solution test command executed 134 tests. All 134 passed, with 0 failed and 0 skipped. The nine new cases cover JVM provider safety and scan progress with partial observations.
- Windows CI is pending the next integration push.

## DEV-019 (2026-12-09)

- Local restore and build passed with the existing NuGet `NU1900` warnings. The built CLI's `--help` command returned JSON and exited successfully.
- The full solution test command executed 136 tests. All 136 passed, with 0 failed and 0 skipped. CLI tests cover an isolated read-only scan, list and inspect, invalid arguments and cancellation.
- Windows CI is pending the next integration push.

## DEV-020 and DEV-023 (2026-12-09)

- Local build passed with 0 errors and four existing NuGet `NU1900` warning instances.
- The full solution test command executed 150 tests. All 150 passed, with 0 failed and 0 skipped. Fourteen new cases cover boundary and identity checks, including detection of a replacement Windows junction.
- Windows CI is pending the next integration push.

## DEV-021, DEV-022 and DEV-024 (2026-12-09)

- Local build passed with 0 errors and four existing NuGet `NU1900` warning instances.
- The full solution test command executed 163 tests. All 163 passed, with 0 failed and 0 skipped. Thirteen new cases exercise tracked descendants, unknown Git status, protected content, cleanup exclusions and blocking precedence.
- Windows CI is pending the next integration push.

## DEV-025, DEV-026 and DEV-027 (2026-12-09)

- The local build passed with 0 warnings and 0 errors after restoring packages and the test-only lock probe.
- The full solution test command executed 170 tests. All 170 passed, with 0 failed and 0 skipped. Seven new cases cover immutable plans, exact approval, expiry, changed members, cancellation, and a second process contending for the same lock.

## DEV-028 and DEV-043 (2026-12-09)

- Restored Microsoft.Data.Sqlite 10.0.15 after the sandboxed network attempt failed. Local build passed with 0 warnings and 0 errors.
- The full solution test command executed 175 tests. All 175 passed, with 0 failed and 0 skipped. The new SQLite fixtures verify migration, restart, immutable records, and intent/result reconciliation.
- Windows CI is pending the next integration push.

## DEV-029 through DEV-042 (2026-12-09)

- `dotnet build DevMop.sln --no-restore --nologo -v:minimal -m:1` passed with 0 warnings and 0 errors.
- `dotnet test DevMop.sln --no-build --no-restore --nologo -v:minimal -m:1` executed 190 tests. All 190 passed, with 0 failed and 0 skipped.
- The fixtures include handle-based file and empty-directory removal, hard-link preservation, plan approval across CLI instances, cache discovery and stable JSON, identity deduplication and a real test process with a bounded timeout.
- Recycling uses a simulated filesystem adapter in the fixture. It verifies action selection and lack of permanent fallback but does not modify the actual Windows Recycle Bin. That integration and remote Windows CI are pending.

## DEV-044 through DEV-052 (2026-12-09)

- Restored Avalonia Desktop, Fluent and Headless 12.1.6 after the sandboxed network attempt failed. Local solution build passed. Three Avalonia obsolete property warnings identified in this build were replaced with the supported placeholder property for the next build.
- The full solution test command executed 193 tests. All 193 passed, with 0 failed and 0 skipped. Added offline headless navigation and workspace flow tests, plus restart history and diagnostic persistence coverage.
- The native self-contained application startup is a separate DEV-053 check.

## DEV-053 (2026-12-09)

- `dotnet build DevMop.sln --no-restore --nologo -v:minimal -m:1` passed with zero errors and seven `NU1900` warnings. NuGet could not retrieve vulnerability metadata. Windows x64 publish also completed with `NU1900` warnings.
- `dotnet test DevMop.sln --no-build --no-restore --nologo -v:minimal -m:1` executed 202 tests across five projects. All passed, with zero failures or skips. The initial run failed two lifecycle tests that pass after fixing dependency metadata reads and wake-up review persistence.
- The same test command with `--filter Category=Security` executed 55 tests. All passed, with zero failures or skips. This supplies local evidence for AC-025. The suite includes scan cancellation, stale plan rejection, protected-file checks, restore verification and interruption handling.
- `packaging/Publish-Windows.ps1` published version `0.1.0-local` to `artifacts/dev-053-verified`. `packaging/Test-WindowsPackage.ps1` passed on the local Windows host, covering the bundled runtime, CLI scan and inspection, malformed arguments, desktop startup, SQLite initialization and fixture file preservation.
- The first clean Windows run built with zero warnings and errors. All 202 solution tests and 55 security-filtered tests passed. The package assertions passed, but the expected invalid-input CLI call left a nonzero exit status for the PowerShell step. The smoke test now runs that check before the successful CLI calls. The local smoke test passed with the CI shell's exit-code handling. [Initial Windows CI run](https://github.com/TuranAktass/DevMop/actions/runs/48320426069)
- A fresh Windows runner built verification commit `57f473a` with zero warnings and errors. All 202 solution tests and all 55 security-filtered tests passed with zero failures or skips. Windows x64 publish and the package smoke test passed, satisfying AC-024 and AC-025. Native Windows Recycle Bin behavior remains a release check. [Successful Windows CI run](https://github.com/TuranAktass/DevMop/actions/runs/48321075026)

## DEV-054 through DEV-069 and DEV-073 (2026-12-09)

- Local solution tests executed 206 cases, with 205 passes and one skip for the native Recycle Bin case. Local restore/build still reported `NU1900` when NuGet audit data was unreachable.
- A targeted Recovery, Lifecycle and Cleanup CLI run passed all 14 tests after the partial restore retry test was extended. Evidence includes refusal after a failed manifest write, restore approval and no-overwrite, mismatch handling, changed cache scope, missing tool guidance and desktop partial state.
- The standalone Python template was exercised with a fixture download for escaped remote URLs, correct bytes, bad hashes and existing destinations. The PowerShell template passed parsing and Windows local path checks.
