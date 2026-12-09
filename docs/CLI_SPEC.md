# CLI contract

```text
devmop scan --root PATH --json
devmop projects list --root PATH
devmop projects inspect ID --root PATH
```

JSON stdout only; progress stderr. Apply requires explicit approval; --yes only for a valid reviewed plan. Exit codes: 0 success, 1 failure, 2 arguments, 3 partial, 4 safety, 5 stale plan, 6 lock, 7 recovery verification, 130 cancelled.

The read-only scan commands accept repeatable `--root PATH` and `--exclude PATH` options. Relative paths resolve against the current directory and that directory is the default scan root. JSON is the default output. List and inspect rescan their chosen roots, and project IDs remain stable while their identity boundary remains the same. `projects inspect` includes physical component IDs for path-scoped lifecycle workflows. `scan` supports anonymized diagnostics, scan modes, dataset export and opt-in shadow inference. See [Discovery v2](DISCOVERY_V2_SPEC.md) for options and persistent corrections.

```text
devmop cleanup plan --project ID --kind build-output --action permanent --root PATH
devmop cleanup plan-cache --cache NuGetHttp --root CACHE_PATH --child ENTRY_PATH --action permanent
devmop cleanup apply PLAN_ID --hash HASH --yes
devmop caches list
devmop caches inspect NuGetHttp
devmop large-files list --root PATH --min-size 500MiB
```

Cleanup planning displays and persists an immutable review. Apply requires the exact digest from that review and explicit approval. Recycling supports approved regular files only. The project providers mostly propose directories, which can be reviewed for permanent cleanup. A cache plan names one child under an explicitly selected cache root. Use absolute paths for both arguments. DevMop checks the current cache scope again when applying the plan. Shared and report-only caches cannot be selected. Large file reports exclude detected cache scopes.

## Recovery and lifecycle

```text
devmop recovery discover --root PATH
devmop recovery verify --root PATH --destination LOCAL_RELATIVE_PATH --repository OWNER/REPO --revision main --remote-file REPO_RELATIVE_PATH
devmop recovery manifest MANIFEST_ID
devmop recovery export MANIFEST_ID --format powershell
devmop recovery export MANIFEST_ID --format python
devmop recovery restore plan MANIFEST_ID --root PATH
devmop recovery restore apply PLAN_ID --hash HASH --yes
devmop hibernate plan --project ID --root PATH
devmop hibernate plan --project ID --root PATH --destination LOCAL_RELATIVE_PATH --repository OWNER/REPO --revision main --remote-file REPO_RELATIVE_PATH
devmop hibernate apply PLAN_ID --hash HASH --yes
devmop lifecycle status --project ID
devmop restore plan --project ID
devmop restore apply PLAN_ID --hash HASH --yes
```

Recovery and hibernation use an absolute local project path. A verified manifest records the resolved commit, file size and content hash. The export command returns the script as a JSON string in `script`. Keep backups of the manifest and generated scripts outside the project.

Wake Up creates a restore plan for verified model bytes. For missing build outputs it returns `manualRequired` with exit code 7, a list of missing paths and the reviewed regeneration recipes. DevMop checks whether a known executable is visible on the local PATH. Follow the recipe to confirm versions and regenerate the outputs, then run lifecycle status again.
