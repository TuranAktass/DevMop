# Provider specification

IEcosystemProvider: Detect, DiscoverArtifacts, CreateRestoreRecipe; IGlobalCacheProvider: Discover, Analyze, ProposeCleanup; IRecoveryProvider: ResolveSource, VerifySource, CreateRecipe. Read-only detection returns evidence, kind, recoverability, logical/allocated size and fingerprint. Safety disposition is separate. Declarative rules cannot execute shell or override exclusions. .NET: bin/obj/TestResults; Python: verified venv and bytecode/tool caches; Node: node_modules; Next: confirmed .next/out; Flutter: build/.dart_tool; Maven: target; Gradle: verified build/.gradle. Resolve global cache locations from tool config/environment, not fixed paths alone. Package manager actions require exact scope; when scope cannot be guaranteed report only.

## Project path rules

A registry takes ecosystem providers and optional rules keyed by provider ID and rule ID. IDs are case insensitive and use ASCII letters, digits, periods, underscores and hyphens. Each rule names one literal path relative to the project and declares whether it expects a file or directory. Rules accept either path separator and reject absolute paths, traversal segments, glob patterns, `.git` and ambiguous Windows path forms.

Resolve a rule against the current scan scope. Resolution checks boundaries and scan exclusions before reading metadata. A directory rule that contains an excluded path is also blocked. Resolution reads the entry and its ancestors without descending through a reparse point. The returned entry is an observation for discovery. The central safety evaluator owns cleanup exclusions, tracked files, protected descendants and authorization.

## .NET provider

The `dotnet` provider detects a project from a visible, regular `.csproj`, `.fsproj` or `.vbproj` file directly in its directory. It uses the same scoped path resolver as the registry to propose existing `bin`, `obj` and `TestResults` directories directly under that project. It reports entry metadata and leaves reclaim estimates to later analysis. Custom MSBuild output locations are outside this rule set.

Build output can generally be regenerated. Historical test results may be irreplaceable, so `TestResults` is proposed with unknown recoverability. The restore recipe is manual guidance to rebuild or run new tests.

## Python provider

The `python` provider recognizes visible `pyproject.toml`, `requirements.txt` and `Pipfile` files in the project directory. Its project root cache rules cover `__pycache__`, `.pytest_cache`, `.mypy_cache` and `.ruff_cache`. Nested cache discovery can use the central traversal.

A Windows `.venv` or `venv` proposal requires a regular `pyvenv.cfg` with an absolute `home` and a Boolean `include-system-site-packages` setting, plus `Scripts/python.exe` and `Lib/site-packages`. The provider checks those paths against scan exclusions and reparse points, accepts configuration files up to 16 KiB and checks the environment fingerprint again before proposing it. Recoverability remains unknown until dependency and toolchain evidence is available. The restore recipe gives manual guidance.

## Node and Next.js providers

The `node` provider requires a valid project `package.json` and checks for conventional npm, pnpm, Yarn and Bun lockfiles. It proposes only the project's own `node_modules`. Lockfile presence is evidence of dependency management. Recoverability remains unknown until the dependency contents and restore requirements are verified.

The `next` provider checks for a declared Next.js dependency. A `.next` directory also needs its build manifest and static assets, while an `out` directory needs its exported 404 page and `_next/static` assets. Custom output paths and incomplete outputs remain outside these rules. The provider reads metadata without evaluating project scripts or Next.js configuration. See the [build directory](https://nextjs.org/docs/app/api-reference/config/next-config-js/distDir), [static assets](https://nextjs.org/docs/app/api-reference/config/next-config-js/assetPrefix), and [static export](https://nextjs.org/docs/15/pages/guides/static-exports) documentation.

## Flutter provider

Project discovery labels a bare `pubspec.yaml` marker as Dart. The `flutter` provider needs a Flutter SDK dependency declared under `dependencies.flutter` or `dev_dependencies.flutter_test`. It uses a YAML parser with a size and depth limit and rejects aliases and documents with multiple roots. Confirmed projects can propose their own `build` and `.dart_tool` directories. [Flutter pubspec reference](https://docs.flutter.dev/tools/pubspec)

## Maven and Gradle providers

Maven reads the module's `pom.xml` with XML external resolution disabled. It proposes conventional `target` directories that contain Maven archiver or compiler markers. Gradle recognizes build or settings files and checks for generated compiler state or a problems report in `build`, and cache metadata in `.gradle`. Central discovery finds nested modules and each provider resolves markers relative to the module it receives. Only supported output layouts produce proposals. [Maven archiver metadata](https://maven.apache.org/shared/maven-archiver/), [Gradle project caches](https://docs.gradle.org/current/userguide/directory_layout.html), [Gradle problems report](https://docs.gradle.org/current/userguide/troubleshooting.html)

## Add a provider

Register the provider in `EcosystemProviderCatalog` or `GlobalCacheCatalog`. Reuse `ProjectPathResolver` for project paths and `CacheLocator` for cache roots. Return a typed observation with its evidence and fingerprint. Treat unknown allocated size as unavailable and use `Unknown` recoverability when a safe restore path has not been established.

Test the intended layout, a similarly named unrelated directory, exclusions, reparse points, missing metadata and cancellation in `TempSandbox`. Providers only read and propose. The plan builder, safety evaluator and executor own authorization and mutation.
