# Discovery v2

Desktop and CLI consume the same scan service. Each authorized, nonoverlapping root has one recursive inventory walk. The walker reports regular entries, excludes configured paths, and skips reparse targets and Git administrative contents. Storage aggregation uses the same observations, including folders suppressed from project discovery.

`DiscoveryResult.Projects` retains the existing project IDs and fields. `LogicalProjects` adds root and container references, working copies, components, evidence, ambiguity and logical size. `FolderDecisions` records classification boundaries and `Relationships` records the verified graph. Artifact providers operate on observed physical project/component paths and emit proposals through the existing read-only contracts. The cleanup and recovery services validate every selected physical target independently.

Use **Scan folders** to choose a persistent mode for a selected root. The **Projects** pane exposes component and copy details, project filters and discovery corrections. A generated-folder correction affects future scan projection. The **Lifecycle** pane uses a selected physical project or component for scoped recipes and history.

```powershell
devmop scan --root D:\Projects --mode SmartDiscovery --diagnostics
devmop scan --root D:\Projects --diagnostics --relative-paths
devmop discovery mode D:\Projects DirectChildFolders
devmop discovery correct D:\Projects\Product\Service ProjectRoot
devmop discovery correct D:\Projects\Product\Service Merge D:\Projects\Product
```

`ProjectRoot` splits out an observed folder. `Merge` transfers a logical group to a target. `Associate` transfers a single observed component. `Container`, `GeneratedOutput` and `Ignore` set folder decisions. `RejectSuggestion` is stored independently so it preserves the folder boundary. Use `discovery clear PATH` to clear the saved decisions for a folder and `discovery list` to inspect local settings. `--no-preferences` is available for read-only fixtures or comparison scans.

CLI JSON keeps local paths for compatibility. `--diagnostics` replaces them and project IDs with per-report aliases, and `--relative-paths` explicitly includes relative names. The desktop ZIP contains anonymized `diagnostics.json`, a text summary and a CSV with names and root-relative paths. Export only the diagnostic JSON when directory names are sensitive. Diagnostics include storage, typed issues, performance, evidence and shadow output. Artifact assessment is pending until central inspection. The desktop export includes safety findings for candidates inspected in that scan session. Reclaim estimates are nullable, and allocated size is an observation with different semantics from space released by cleanup.
