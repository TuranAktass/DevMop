# Project boundaries

| Mode | Boundary |
| --- | --- |
| SmartDiscovery | Nearest repository and verified build relationships. An isolated marker can form a candidate when evidence indicates its own folder. Unresolved nested candidates remain separate with an ambiguity indicator. |
| DirectChildFolders | Each included immediate folder forms one logical group. Standalone root-level manifests can still describe a project at the root. |
| GitRepositories | Group by observed Git boundaries. Unverified pointers can retain ambiguous repository candidates. |
| SingleProject | Group under the configured scan root, with explicitly corrected boundaries taking precedence. |

User corrections select observed folders only. Explicit splits and containers block automatic graph merges. Safe traversal and bounded reads apply to every mode. Verified relationships join candidates within compatible boundaries. Linked worktrees are the exception that can connect distinct authorized roots. A worktree pointer, common directory, administrative HEAD, and reverse pointer must agree. Outside or stale metadata stays unresolved. Submodules and independently nested repositories receive their own repository boundaries. Bare administrative stores can support linked worktrees when the common directory is in scope.

.NET `.sln`, `.slnx`, and literal `ProjectReference` edges deduplicate the same build unit referenced repeatedly. Directory.Build and package configuration files are context. The scanner skips conditional or dynamic project references. Node sees manifest dependency evidence for Next.js and bounded literal npm, Yarn, pnpm and Lerna workspace patterns. Gradle supports static `include` declarations and Maven reads literal top-level modules. Flutter recognizes common dependency layouts and groups observed platform components. Python recognizes standard marker files and virtual environment structure. Discovery never executes project code.

Context determines discovery suppression. Examples include a dependency layout, .NET generated markers, Playwright browser distribution metadata, virtual environment layout and repeated numbered fixture manifests in benchmark context. Generic folder names remain visible for classification. Folder classification has no effect on protection, recoverability or execution rights. The central descendant policy independently protects source markers that Discovery v2 recognizes.
