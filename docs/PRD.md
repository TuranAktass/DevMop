# Product requirements

Windows-first, desktop + CLI, open source, local-first, selected roots and global caches, manual approval only. No account or mandatory telemetry.

## v0.1
Discover workspaces and mixed/nested projects (.NET, Python, Node/Next, Flutter, Maven, Gradle); show logical and allocated sizes separately; configurable roots/exclusions; safe cleanup review and audit; global cache management for NuGet, pip, npm/pnpm, Maven, Gradle, Pub; HF/PyTorch discovery; read-only large-file analysis (100 MiB default). Desktop and CLI share engine. Offline core, cancellation, partial results.

## v1.0
Hugging Face immutable source and content verification, manifest and script export, restore, Hibernate/Wake Up with explicit approval and best-effort dependency recovery. No full-disk scans, automatic cleaning, Docker or LLM dependency in scope.

## Screens
Dashboard, Projects, Project Details, Global Caches, Large Files, Cleanup Review, Execution, History, Settings; v1 Recovery and Hibernated.

## Success
No unapproved deletion; protected data survives; accurately communicate estimated vs actual reclaimed space; clean Windows distribution.
