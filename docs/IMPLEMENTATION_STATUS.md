# Implementation status

Source of truth for task completion: `tasks/backlog.json`. Update this page after each verified task.

As of 2026-12-08: 3 of 75 tasks complete; 72 remain. The current implementation is a buildable foundation and domain model, not a usable storage cleaner or v1.0 release.

| Task | State | Evidence |
| --- | --- | --- |
| DEV-001 | done | Seven .NET 10 projects and solution; build passed; commit `efdb35c`. |
| DEV-002 | done | Central package/build settings, SDK pin and Windows CI; local build passed; Windows CI run `48104991006` succeeded; commit `efdb35c`. The initial CI run had no tests. |
| DEV-003 | done | Domain models and invariant suite; 16 tests passed locally; commit `fe71dbb`. |

Current active task: DEV-004 (application and provider contracts). Other dependency-ready tasks: DEV-005 (test sandbox and architecture tests), DEV-006 (logging and settings), and DEV-045 (Avalonia initialization). Safety-sensitive implementation must follow its listed dependencies and fixture-only test policy.

After DEV-003 is pushed, verify its Windows CI run before treating its remote verification as complete. Do not interpret a green test command as proof that tests executed; record counts.
