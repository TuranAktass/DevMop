using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;

namespace DevMop.Application.Lifecycle;

public sealed record DependencyInput(string FileName, string Sha256);

public sealed record DependencyRecipe(string Technology, string Toolchain, bool IsBestEffort,
    ImmutableArray<DependencyInput> Inputs, string Instructions, string ScriptWarning);

public sealed class DependencyRecipePlanner(ScanScope scope, IReadOnlyFileSystem files)
{
    private const int MaximumMetadataBytes = 1024 * 1024;
    private static readonly Definition[] Definitions =
    [
        new(".NET", "dotnet", ["packages.lock.json"], ["global.json"],
            "Use dotnet restore --locked-mode for projects with packages.lock.json. Rebuild using the reviewed project configuration.",
            "MSBuild evaluates project and imported files. Review them before restoring or building."),
        new("Node", "node and the project package manager", ["package-lock.json", "npm-shrinkwrap.json", "pnpm-lock.yaml", "yarn.lock"],
            [".nvmrc", ".node-version"], "Use the project's frozen lockfile mode. For npm, review the dependency tree before using npm ci --ignore-scripts; npm ci replaces node_modules.",
            "Package lifecycle scripts and builds can run code. Review .npmrc and package scripts before enabling them."),
        new("Python", "Python", ["uv.lock", "poetry.lock", "Pipfile.lock"], [".python-version"],
            "Create an empty virtual environment with the project's Python version and use the lockfile's package manager in frozen mode.",
            "Source distributions and build backends can run code when installed."),
        new("Dart", "Flutter or Dart SDK", ["pubspec.lock"], [".fvmrc", ".flutter-version"],
            "Use the pinned SDK and restore dependencies from pubspec.lock before regenerating build outputs.",
            "Review package build hooks before running a build."),
        new("Maven", "JDK and Maven", [], [".mvn/wrapper/maven-wrapper.properties"],
            "Review pom.xml and use the expected Maven and JDK versions to regenerate target outputs.",
            "Maven plugins and wrapper scripts can run code."),
        new("Gradle", "JDK and Gradle", ["gradle.lockfile"], ["gradle/wrapper/gradle-wrapper.properties"],
            "Use the reviewed Gradle wrapper and JDK. Keep dependency locking enabled while regenerating build outputs.",
            "Gradle build scripts and wrapper scripts can run code.")
    ];

    public async ValueTask<Outcome<ImmutableArray<DependencyRecipe>>> PrepareAsync(ProjectDescriptor project,
        IEnumerable<string> technologies, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var resolver = new ProjectPathResolver(scope, files);
        var root = await resolver.OpenProjectAsync(project, cancellationToken);
        if (!root.IsSuccess) return Outcome<ImmutableArray<DependencyRecipe>>.Failure(root.Error!.Code);
        var requested = technologies.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var recipes = ImmutableArray.CreateBuilder<DependencyRecipe>();
        foreach (var definition in Definitions.Where(item => requested.Contains(item.Technology)))
        {
            var locks = await ObserveAsync(resolver, project, definition.LockFiles, cancellationToken);
            if (!locks.IsSuccess) return Outcome<ImmutableArray<DependencyRecipe>>.Failure(locks.Error!.Code);
            var pins = await ObserveAsync(resolver, project, definition.ToolchainFiles, cancellationToken);
            if (!pins.IsSuccess) return Outcome<ImmutableArray<DependencyRecipe>>.Failure(pins.Error!.Code);
            var bestEffort = locks.Value.Length != 1 || pins.Value.IsEmpty || definition.Technology is "Maven" or "Gradle";
            recipes.Add(new DependencyRecipe(definition.Technology, definition.Toolchain, bestEffort,
                locks.Value.AddRange(pins.Value), definition.Instructions, definition.Warning));
        }
        return Outcome<ImmutableArray<DependencyRecipe>>.Success(recipes.ToImmutable());
    }

    private async ValueTask<Outcome<ImmutableArray<DependencyInput>>> ObserveAsync(ProjectPathResolver resolver,
        ProjectDescriptor project, IEnumerable<string> relativePaths, CancellationToken cancellationToken)
    {
        var inputs = ImmutableArray.CreateBuilder<DependencyInput>();
        foreach (var relative in relativePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var before = await resolver.ResolveAsync(project, relative, FileSystemEntryKind.File, cancellationToken);
            if (before.Error?.Code == ApplicationErrorCode.MissingPath) continue;
            if (!before.IsSuccess) return Outcome<ImmutableArray<DependencyInput>>.Failure(before.Error!.Code);
            var content = await files.ReadTextAsync(before.Value!.Path, MaximumMetadataBytes, cancellationToken);
            if (!content.IsSuccess) return Outcome<ImmutableArray<DependencyInput>>.Failure(content.Error!.Code);
            var after = await resolver.ResolveAsync(project, relative, FileSystemEntryKind.File, cancellationToken);
            if (!after.IsSuccess || before.Value.Fingerprint is null || before.Value.Fingerprint != after.Value!.Fingerprint)
                return Outcome<ImmutableArray<DependencyInput>>.Failure(ApplicationErrorCode.StaleState);
            if (!string.IsNullOrWhiteSpace(content.Value))
                inputs.Add(new DependencyInput(relative, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content.Value)))));
        }
        return Outcome<ImmutableArray<DependencyInput>>.Success(inputs.ToImmutable());
    }

    private sealed record Definition(string Technology, string Toolchain, string[] LockFiles, string[] ToolchainFiles,
        string Instructions, string Warning);
}
