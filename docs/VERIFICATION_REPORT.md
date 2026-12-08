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
