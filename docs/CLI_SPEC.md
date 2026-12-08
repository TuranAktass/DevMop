# CLI contract

```text
devmop roots add PATH
devmop roots list
devmop scan --root PATH --json
devmop projects list
devmop projects inspect ID
devmop large-files list --min-size 500MiB
devmop caches list
devmop cleanup plan --project ID --kind build-output
devmop cleanup apply PLAN_ID
devmop recovery verify ARTIFACT_ID
devmop recovery export MANIFEST_ID --format powershell
devmop hibernate plan --project ID
devmop hibernate apply PLAN_ID
devmop restore plan --project ID
devmop restore apply PLAN_ID
```

JSON stdout only; progress stderr. Apply requires explicit approval; --yes only for a valid reviewed plan. Exit codes: 0 success, 1 failure, 2 arguments, 3 partial, 4 safety, 5 stale plan, 6 lock, 7 recovery verification, 130 cancelled.
