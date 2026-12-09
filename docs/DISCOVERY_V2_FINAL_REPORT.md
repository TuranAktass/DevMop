# Discovery v2 implementation report

## Baseline and verified changes

The local scanner emitted one project per marker directory. It pruned common names during discovery, walked the same roots again for storage, then asked every artifact provider about each project. The workspace resolver treated `.git` as a boundary marker without distinguishing common directories. Flutter and Next.js detection already existed in artifact providers, while the project export showed Dart and Node marker labels. The desktop scanner already ran on a worker thread. Frequent progress updates and independent project inspection traversals added overhead.

Discovery v2 collects exact global storage and folder observations together, resolves structural relationships and Git worktree backlinks, and builds a logical project hierarchy. Ecosystem providers use bounded static metadata. Contextual suppression retains storage coverage. Desktop and CLI expose typed issues, elapsed phases, folder decisions and model suggestions. SQLite schema 7 stores per-root modes and local corrections. The original 75-task history remains separate from [the Discovery v2 backlog](../tasks/discovery-v2.json).

The equivalent 30,246-file fixture dropped from **236 projects to 6** and from **10.83 s to 4.07 s** median process elapsed time. Storage totals matched exactly. The run used the starting local executable built from the completed-work working tree and SDK 10.0.400. A separate starting scan of the historical 30,000-file shallow fixture returned 100 projects and took 5,810, 5,619 and 6,104 ms. [Measurement details](intelligence/PERFORMANCE_REPORT.md)

## Safety and verification

Exact file-identity aggregation, scope validation and link protection remain in the scan. The central safety policy independently recognizes additional protected source markers. Cleanup and restore still require immutable reviewed plans, approvals, revalidation, journal and locks. Tests use isolated fixtures and include malicious manifest content, outside pointers, links, overlap, hard links, user corrections, cancellation and incorrect model predictions. Generated classification does not create executable cleanup entries. Desktop scan assessment remains read-only and scoped to the inspected candidates.

The starting suite passed 206 tests and skipped one gated native Recycle Bin fixture. The follow-up Release run passed 220 tests with one gated fixture skipped. The local security-filtered run passed 62 tests and skipped the same gated fixture. Hosted Windows CI runs the native fixture separately.

## Experimental and open

The synthetic holdout found no improvement from ML.NET SDCA, character TF-IDF, FastForest or LightGBM. Shadow mode is opt-in and scores can abstain. Real-world false-positive, false-negative and merge error rates remain unvalidated. A trained relationship scorer, independently licensed reference corpus and production model remain open. Source text, local paths and repository names are outside model input. The original private 996,302-entry scan was not repeated. [Evaluation](intelligence/EVALUATION_REPORT.md)

Discovery reads a bounded subset of workspace and build languages. Conditional/generated build relationships, custom Gradle module remapping, complex YAML layouts and pointers to administrative stores outside scan roots can be unresolved. IDs are path- or common-directory-based. Relocations and revised user boundaries can create a different ID. Physical reclaim is unknown without further filesystem evidence. Per-project storage is logical, not hard-link deduplicated across groups. Large-tree desktop responsiveness is supported by worker execution and throttled progress, with headless workflow coverage and no measured UI frame-time benchmark.

## Launch and verification

```powershell
dotnet restore DevMop.sln
dotnet build DevMop.sln --no-restore
dotnet test DevMop.sln --no-build --no-restore
dotnet test DevMop.sln --no-build --no-restore --filter Category=Security
dotnet run --project src/DevMop.Desktop
dotnet run --project src/DevMop.Cli -- scan --root PATH --diagnostics
```

For model tooling, use the separate [training guide](intelligence/TRAINING_GUIDE.md). Diagnostics and opt-in dataset exports stay local.

## Git checkpoint

The working tree started on `c86fb9b` with 120 modified or untracked paths. The integration branch uses the previously verified Windows baseline `7dd8ff4` so unrelated in-progress work can remain in the original checkout. Discovery v2 landed at `3904662` on the verification branch.

The first hosted run passed the Debug build, full suite, security suite, native Recycle Bin test and executable smoke test. Its Release packaging job exposed an executable release race after a tool-probe timeout. Commit `489f2f6` adds a bounded wait for process exit. The next run passed Release tests, installer and portable archive smoke tests. Its security rerun showed that Windows file sharing could still prevent an immediate exclusive open. The fixture now checks termination by process ID independently of file sharing. [First hosted run](https://github.com/TuranAktass/DevMop/actions/runs/48380137322) [Package run](https://github.com/TuranAktass/DevMop/actions/runs/48381463519)
