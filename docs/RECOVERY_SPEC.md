# Recovery specification

Manifest schema v1: project identifier, relative destination, repository, immutable revision, remote filename, SHA256, size, verification state, restore recipe. Never store tokens. Filename and repository metadata alone are insufficient content verification. Private/gated access must be checked. Source can disappear later. Persist manifest outside cleanup roots before approved deletion. Download to same-volume temporary partial path, verify SHA256 and size, then move without overwrite. Export safe PowerShell/Python scripts. Hibernate only approved recoverable artifacts; lockfile/toolchain checks, warn on best-effort recipes and package lifecycle scripts. Wake Up requires reviewed restore plan; report partial state and reconcile external regeneration.

## Discover and verify

Enter the model source directly or place a `.devmop-model-sources.json` file at the project root.

```json
{
  "models": [
    {
      "relativeDestination": "models/weights.safetensors",
      "repository": "owner/repo",
      "revision": "main",
      "remoteFileName": "weights.safetensors"
    }
  ]
}
```

Discover reports source references. Verify resolves the repository revision to a commit and compares the remote size and SHA-256 with the local file. A repository whose access is gated or private can use `HF_TOKEN` in the process environment. Keep access credentials out of project configuration, manifests and exported scripts. Local model deletion requires a separate plan and repeats verification before removing the reviewed file.

## Restore without DevMop

Export a verified manifest as a standalone Python 3 or PowerShell 7 script. Keep it on a separate drive or in a backed-up directory. Run it from a terminal with `--root ABSOLUTE_PATH` for Python or `-Root ABSOLUTE_PATH` for PowerShell. Choose a local project folder. The script checks the downloaded size and SHA-256 and refuses existing destinations. Interrupted PowerShell runs may leave a uniquely named `.partial` file beside the destination.

The DevMop restore workflow requires existing destination directories, an explicit review and a matching plan hash. A restore whose remote content is unavailable stops and records the result in History. Review a new plan after resolving the problem.

## Hibernate and Wake Up

Hibernate permanently removes reviewed regenerable build outputs or a separately verified model. It preserves project source and lockfiles. Wake Up restores verified model content through the restore executor. For build outputs, review the recorded lockfile and toolchain instructions, use the expected toolchain to rebuild, then refresh the lifecycle state. Review package hooks and build scripts before running them. DevMop displays best-effort instructions for environments without sufficient pinning.
