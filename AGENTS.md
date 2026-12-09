# Agent instructions

Read docs/SAFETY_MODEL.md and the assigned task before editing. Providers propose; only centralized executor mutates. Desktop and CLI share application contracts. Never delete without immutable approved plan and revalidation; fail closed for tracked files, protected descendants, links and unknown boundaries. No arbitrary shell commands. No secrets in logs/manifests. No automatic overwrite on restore. Use isolated test fixtures, bounded concurrency, cancellation and typed errors. Report build/test evidence, deviations and risks. Do not change shared contracts without review.

Discovery v2 status lives in `tasks/discovery-v2.json`. Folder classifications, grouping corrections and model suggestions affect discovery only. Keep review indexes, local datasets and model artifacts out of Git. See `docs/PROJECT_BOUNDARY_SPEC.md` and `docs/intelligence/ARCHITECTURE.md`.
