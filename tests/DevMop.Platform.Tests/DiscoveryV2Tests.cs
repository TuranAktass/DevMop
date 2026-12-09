using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Text.Json;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Infrastructure.Intelligence;
using DevMop.Infrastructure.Persistence;
using DevMop.Platform.Windows;
using DevMop.Providers;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class DiscoveryV2Tests
{
    private static readonly WindowsFileSystemReader Files = new();

    [Fact]
    public async Task SolutionsAndReferencesDeduplicateUnitsAndRemainStable()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("product/First.slnx", "<Solution><Project Path='src/A.csproj'/><Project Path='tests/B.fsproj'/></Solution>");
        sandbox.WriteFile("product/Second.slnx", "<Solution><Project Path='src/A.csproj'/></Solution>");
        sandbox.WriteFile("product/Third.sln", "Project(\"{ABC}\") = \"A\", \"src\\A.csproj\", \"{DEF}\"\nEndProject\n");
        sandbox.WriteFile("product/src/A.csproj", "<Project><ItemGroup><ProjectReference Include='../lib/C.vbproj'/></ItemGroup></Project>");
        sandbox.WriteFile("product/tests/B.fsproj", "<Project/>");
        sandbox.WriteFile("product/lib/C.vbproj", "<Project/>");
        sandbox.WriteFile("product/Directory.Build.props", "<Project/>");
        sandbox.WriteFile("product/Directory.Build.targets", "<Project/>");
        sandbox.WriteFile("product/Directory.Packages.props", "<Project/>");
        var scan = await ScanAsync(sandbox.Root);
        var product = Assert.Single(scan.Discovery.Projects);
        var group = Assert.Single(scan.Discovery.LogicalProjects);
        Assert.Equal(sandbox.Resolve("product"), product.Path);
        Assert.Equal(3, group.Components.Length);
        Assert.Single(group.Components.Where(item => item.Classification == FolderClassification.TestComponent));
        Assert.Equal(4, scan.Discovery.Relationships.Count(edge => edge.Relationship == DiscoveryRelationship.SolutionMembership));
        Assert.Contains(scan.Discovery.Relationships, edge => edge.Relationship == DiscoveryRelationship.ProjectReference);
        Assert.Equal(product.Id, Assert.Single((await ScanAsync(sandbox.Root)).Discovery.Projects).Id);
        Assert.Equal(scan.Storage!.LogicalBytes, group.LogicalBytes);
    }

    [Fact]
    public async Task LargeBenchmarkFixturesAndDistributionsStayVisibleInStorage()
    {
        using var sandbox = new TempSandbox();
        MakeGit(sandbox, "product");
        sandbox.WriteFile("product/src/app.csproj", "<Project/>");
        sandbox.WriteFile("product/src/bin/Debug/net10.0/app.deps.json", "{}");
        sandbox.WriteFile("product/src/bin/Debug/net10.0/.playwright/package/browsers.json", "{}");
        sandbox.WriteFile("product/src/bin/Debug/net10.0/.playwright/package/cli.js", "");
        sandbox.WriteFile("product/src/bin/Debug/net10.0/.playwright/package/package.json", "{}");
        sandbox.WriteFile("product/artifacts/run/benchmark.json", "{}");
        for (int i = 0; i < 220; i++) sandbox.WriteFile($"product/artifacts/run/workspace/project-{i:D4}/fixture.csproj", "<Project/>");
        var result = await ScanAsync(sandbox.Root);
        Assert.Equal(ScanStatus.Completed, result.Status);
        Assert.Single(Assert.Single(result.Discovery.LogicalProjects).Components);
        Assert.Equal(226, result.Storage!.FileEntries);
        Assert.Equal(220, result.Discovery.FolderDecisions.Count(item => item.Classification == FolderClassification.BenchmarkFixture));
        Assert.Contains(result.Discovery.FolderDecisions, item => item.Classification == FolderClassification.BuildOutput);
        Assert.Contains(result.Issues, issue => issue.Kind == ScanIssueKind.ExpectedSkip);
        Assert.Equal(0, result.Metrics!.RepeatedRootTraversals);
    }

    [Fact]
    public async Task GitBacklinksJoinPhysicalCopiesAndNestedRepositoriesRemainSeparate()
    {
        using var sandbox = new TempSandbox();
        MakeGit(sandbox, "primary");
        MakeGit(sandbox, "primary/vendor");
        sandbox.WriteFile("primary/package.json", "{}");
        sandbox.WriteFile("primary/vendor/requirements.txt", "");
        foreach (var branch in new[] { "one", "two" })
        {
            sandbox.WriteFile($"copies/{branch}/.git", $"gitdir: ../../primary/.git/worktrees/{branch}\n");
            sandbox.WriteFile($"copies/{branch}/package.json", "{}");
            sandbox.WriteFile($"primary/.git/worktrees/{branch}/HEAD", "ref: refs/heads/topic\n");
            sandbox.WriteFile($"primary/.git/worktrees/{branch}/commondir", "../..\n");
            sandbox.WriteFile($"primary/.git/worktrees/{branch}/gitdir", sandbox.Resolve($"copies/{branch}/.git") + "\n");
        }
        sandbox.WriteFile("stale/.git", "gitdir: ../primary/.git/worktrees/one\n");
        sandbox.WriteFile("stale/package.json", "{}");
        var result = await ScanAsync(sandbox.Root);
        Assert.Equal(3, result.Discovery.Projects.Length);
        var group = Assert.Single(result.Discovery.LogicalProjects, item => item.WorkingCopies.Length == 3);
        Assert.Equal(2, group.WorkingCopies.Count(copy => copy.Linked));
        Assert.All(group.WorkingCopies, copy => Assert.Equal(2, copy.LogicalBytes));
        Assert.Equal(2, result.Discovery.Relationships.Count(edge => edge.Relationship == DiscoveryRelationship.SharedGitDirectory));
        Assert.Contains(result.Issues, issue => issue.Kind == ScanIssueKind.MetadataInvalid && issue.Path.EndsWith("stale"));
        Assert.DoesNotContain(result.Proposals, proposal => group.WorkingCopies.Any(copy => copy.Path == proposal.Path));
    }

    [Fact]
    public async Task WorkspaceMavenGradleAndFlutterRelationshipsUseLiteralEvidence()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("web/package.json", "{\"workspaces\":[\"apps/*\",\"packages/**\"]}");
        sandbox.WriteFile("web/apps/site/package.json", "{\"dependencies\":{\"next\":\"15\"}}");
        sandbox.WriteFile("web/packages/common/package.json", "{}");
        sandbox.WriteFile("web/node_modules/dep/package.json", "{}");
        sandbox.WriteFile("mobile/pubspec.yaml", "name: app\ndependencies:\n  flutter:\n    sdk: flutter\n");
        sandbox.WriteFile("mobile/android/settings.gradle", "include ':app'");
        sandbox.WriteFile("mobile/android/app/build.gradle", "plugins {}\n");
        sandbox.WriteFile("mobile/ios/Runner.xcodeproj/project.pbxproj", "// fixture");
        sandbox.WriteFile("pure/pubspec.yaml", "name: plain\n");
        sandbox.WriteFile("java/pom.xml", "<project><modules><module>module</module></modules></project>");
        sandbox.WriteFile("java/module/pom.xml", "<project/>");
        sandbox.WriteFile("gradle/settings.gradle.kts", "include(\":module\")\n");
        sandbox.WriteFile("gradle/module/build.gradle.kts", "plugins {}\n");
        var result = await ScanAsync(sandbox.Root);
        Assert.Equal(5, result.Discovery.Projects.Length);
        Assert.Contains(result.Discovery.Technologies, item => item.Name == "Next.js");
        Assert.Contains(result.Discovery.Technologies, item => item.Name == "Flutter");
        Assert.Contains(result.Discovery.Technologies, item => item.Name == "Dart");
        var web = Assert.Single(result.Discovery.Projects, item => item.DisplayName == "web");
        Assert.Equal(3, Assert.Single(result.Discovery.LogicalProjects, item => item.ProjectId == web.Id).Components.Length);
        var mobile = Assert.Single(result.Discovery.Projects, item => item.DisplayName == "mobile");
        Assert.Equal(3, Assert.Single(result.Discovery.LogicalProjects, item => item.ProjectId == mobile.Id).Components.Length);
        Assert.Contains(result.Discovery.Relationships, link => link.Relationship == DiscoveryRelationship.NativePlatform);
        Assert.Contains(result.Discovery.Relationships, link => link.Relationship == DiscoveryRelationship.WorkspaceMembership && link.To.EndsWith("module"));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task ValidSourceNamesAndCustomCorrectionsDoNotTurnIntoCleanupAuthorization()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("project/requirements.txt", "");
        sandbox.WriteFile("project/build/package.json", "{}");
        sandbox.WriteFile("project/artifacts/setup.py", "raise RuntimeError('must never execute')");
        sandbox.WriteFile("project/alternate-env/pyvenv.cfg", "home = C:\\Python\n");
        sandbox.WriteFile("project/alternate-env/Lib/site-packages/package/package.json", "{}");
        var cache = sandbox.WriteFile("project/custom-cache/keep.txt", "user data");
        var result = await ScanAsync(sandbox.Root, new DiscoveryOptions
        {
            Overrides = [new(sandbox.Resolve("project/custom-cache"), DiscoveryCorrection.GeneratedOutput)]
        });
        Assert.Contains(result.Discovery.Projects, project => project.DisplayName == "build");
        Assert.Contains(result.Discovery.Projects, project => project.DisplayName == "artifacts");
        Assert.Contains(result.Discovery.FolderDecisions, folder => folder.Classification == FolderClassification.DependencyDirectory);
        Assert.Contains(result.Discovery.FolderDecisions, folder => folder.Classification == FolderClassification.GeneratedOutput);
        Assert.DoesNotContain(result.Proposals, proposal => cache.StartsWith(proposal.Path, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("user data", File.ReadAllText(cache));
    }

    [Fact]
    public async Task ModesAndPersistentMergeAndSplitUseOnlyObservedFolders()
    {
        using var sandbox = new TempSandbox();
        var state = sandbox.CreateDirectory("state");
        var root = sandbox.CreateDirectory("workspace");
        sandbox.WriteFile("workspace/first/requirements.txt", "");
        sandbox.WriteFile("workspace/second/src/package.json", "{}");
        var first = sandbox.Resolve("workspace/first");
        var second = sandbox.Resolve("workspace/second/src");
        var store = new SqliteStore(state);
        Assert.Equal(2, (await ScanAsync(root)).Discovery.Projects.Length);
        Assert.True((await store.SaveDiscoveryOverrideAsync(new(second, DiscoveryCorrection.Merge, first))).IsSuccess);
        var reopened = new SqliteStore(state);
        var options = (await reopened.ReadDiscoveryPreferencesAsync()).Value!;
        var merged = await ScanAsync(root, options);
        Assert.Equal(2, Assert.Single(merged.Discovery.LogicalProjects).WorkingCopies.Length);
        Assert.Equal(ProjectDiscovery.IdentityForPath(first), Assert.Single(merged.Discovery.Projects).Id);
        Assert.True((await reopened.SaveDiscoveryOverrideAsync(new(second, DiscoveryCorrection.ProjectRoot))).IsSuccess);
        Assert.Equal(2, (await ScanAsync(root, (await store.ReadDiscoveryPreferencesAsync()).Value!)).Discovery.Projects.Length);
        Assert.Equal(2, (await ScanAsync(root, new() { DefaultMode = DiscoveryMode.DirectChildFolders })).Discovery.Projects.Length);
        Assert.Single((await ScanAsync(root, new() { DefaultMode = DiscoveryMode.SingleProject })).Discovery.Projects);
        Assert.Empty((await ScanAsync(root, new() { DefaultMode = DiscoveryMode.GitRepositories })).Discovery.Projects);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task SkipsUnsafeEntriesAndReportsUnavailableRootsWithoutDoubleCountingHardLinks()
    {
        using var sandbox = new TempSandbox();
        using var target = new TempSandbox();
        var primary = sandbox.WriteFile("code/data.bin", "data");
        Assert.True(CreateHardLink(sandbox.Resolve("code/alias.bin"), primary, IntPtr.Zero));
        target.WriteFile("package.json", "{}");
        _ = WindowsJunctionFixture.Create(sandbox, "escape", target);
        var roots = new[] { Root(sandbox.Root), Root(sandbox.Resolve("code")), Root(sandbox.Resolve("missing")) };
        var scope = (await new ScanRootResolver(Files).ResolveForScanAsync(roots, [], default)).Value!;
        var result = await RunAsync(scope);
        Assert.Single(scope.Roots);
        Assert.Equal(ScanStatus.Partial, result.Status);
        Assert.Empty(result.Discovery.Projects);
        Assert.Equal(8, result.Storage!.LogicalBytes);
        Assert.Equal(4, result.Storage.UniqueLogicalBytes);
        Assert.Contains(result.Issues, issue => issue.Kind == ScanIssueKind.ProtectedEntry);
        Assert.Contains(result.Issues, issue => issue.Code == ApplicationErrorCode.MissingPath);
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task MaliciousMetadataAndOutsideGitPointerCannotReadOrGroupOutsideScope()
    {
        using var sandbox = new TempSandbox();
        using var other = new TempSandbox();
        var outside = other.WriteFile("secret.txt", "do not read");
        sandbox.WriteFile("invalid/inject.csproj", $"<!DOCTYPE Project [<!ENTITY e SYSTEM '{new Uri(outside)}'>]><Project>&e;</Project>");
        sandbox.WriteFile("invalid/package.json", "[1,2,3]");
        sandbox.WriteFile("pointer/.git", $"gitdir: {other.Root}\n");
        sandbox.WriteFile("pointer/setup.cfg", "[metadata]");
        var result = await ScanAsync(sandbox.Root);
        Assert.Equal("pointer", Assert.Single(result.Discovery.Projects).DisplayName);
        Assert.Contains(result.Issues, issue => issue.Path.EndsWith(".csproj") && issue.Kind == ScanIssueKind.MetadataInvalid);
        Assert.DoesNotContain(other.Root, JsonSerializer.Serialize(result));
        Assert.Equal("do not read", File.ReadAllText(outside));
    }

    [Fact]
    [Trait("Category", "Security")]
    public async Task ModelsAbstainAndUnavailableModelsFallBackWhileIncorrectPredictionsStayInShadow()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("secret-name/package.json", "{}");
        var model = new LinearModelPayload("fixture", FolderFeatureSchema.Version, 1, "multinomial-logistic", "fixture",
            "test only", "fixture", [FolderClassification.GeneratedOutput, FolderClassification.ProjectRoot],
            [new float[FolderFeatureSchema.Names.Length], new float[FolderFeatureSchema.Names.Length]], [0, 0], .7f, .2f);
        var valid = sandbox.WriteFile("equal.json", JsonSerializer.Serialize(LinearFolderModel.Package(model)));
        var loader = await LinearFolderModel.LoadAsync(valid);
        Assert.True(loader.IsSuccess);
        var result = await ScanAsync(sandbox.Root, new() { SuggestionEngine = loader.Value, CollectFeatures = true });
        Assert.All(result.Suggestions, suggestion => Assert.Null(suggestion.Prediction));
        Assert.DoesNotContain("secret-name", JsonSerializer.Serialize(result.FolderSamples));
        var wrong = sandbox.WriteFile("wrong.json", JsonSerializer.Serialize(LinearFolderModel.Package(model with { Bias = [4, 0] })));
        var disagree = await ScanAsync(sandbox.Root, new() { SuggestionEngine = (await LinearFolderModel.LoadAsync(wrong)).Value });
        Assert.Single(disagree.Discovery.Projects);
        Assert.Contains(disagree.Suggestions, suggestion => suggestion.Baseline == FolderClassification.ProjectRoot && suggestion.Disagrees);
        var corrupt = sandbox.WriteFile("corrupt.json", "malformed");
        Assert.Equal(ApplicationErrorCode.InvalidInput, (await LinearFolderModel.LoadAsync(corrupt)).Error!.Code);
        var incompatible = sandbox.WriteFile("incompatible.json", JsonSerializer.Serialize(LinearFolderModel.Package(model with { FeatureSchemaVersion = 99 })));
        Assert.Equal(ApplicationErrorCode.Unsupported, (await LinearFolderModel.LoadAsync(incompatible)).Error!.Code);
        Assert.Equal(ApplicationErrorCode.MissingPath, (await LinearFolderModel.LoadAsync(sandbox.Resolve("missing.json"))).Error!.Code);
    }

    [Fact]
    public async Task CancellingDuringOptionalClassificationRetainsTheDeterministicHierarchy()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("project/package.json", "{}");
        using var cancellation = new CancellationTokenSource();
        var result = await ScanAsync(sandbox.Root, new() { SuggestionEngine = new CancelModel(cancellation) }, cancellation.Token);
        Assert.Equal(ScanStatus.Cancelled, result.Status);
        Assert.Single(result.Discovery.Projects);
        Assert.Empty(result.Suggestions);
    }

    [Fact]
    public async Task RelationshipScoringOnlySuggestsNearbyAmbiguousProjectsAboveItsOwnThreshold()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("project/package.json", "{}");
        sandbox.WriteFile("project/plugin/deep/package.json", "{}");
        sandbox.WriteFile("other/package.json", "{}");
        var suggestions = await ScanAsync(sandbox.Root, new() { RelationshipEngine = new RelationshipModel(.9f) });
        Assert.Equal(3, suggestions.Discovery.Projects.Length);
        var edge = Assert.Single(suggestions.RelationshipSuggestions);
        Assert.Equal(sandbox.Resolve("project"), suggestions.Discovery.Projects.Single(project => project.Id == edge.NearbyProjectId).Path);
        var abstained = await ScanAsync(sandbox.Root, new() { RelationshipEngine = new RelationshipModel(.6f) });
        Assert.Empty(abstained.RelationshipSuggestions);
        var manual = await ScanAsync(sandbox.Root, new()
        {
            RelationshipEngine = new RelationshipModel(.9f),
            Overrides = [new(sandbox.Resolve("project/plugin/deep"), DiscoveryCorrection.ProjectRoot)]
        });
        Assert.Empty(manual.RelationshipSuggestions);
    }

    [Fact]
    public async Task BareRepositoryCanLinkPhysicalCopiesAcrossExplicitRoots()
    {
        using var sandbox = new TempSandbox();
        sandbox.CreateDirectory("store/objects");
        sandbox.CreateDirectory("store/refs");
        sandbox.WriteFile("store/HEAD", "ref: refs/heads/main\n");
        foreach (var name in new[] { "first", "second" })
        {
            sandbox.WriteFile($"{name}/.git", $"gitdir: ../store/worktrees/{name}\n");
            sandbox.WriteFile($"{name}/A.csproj", "<Project/>");
            sandbox.WriteFile($"store/worktrees/{name}/HEAD", "ref: refs/heads/topic\n");
            sandbox.WriteFile($"store/worktrees/{name}/commondir", "../..\n");
            sandbox.WriteFile($"store/worktrees/{name}/gitdir", sandbox.Resolve($"{name}/.git"));
        }
        var paths = new[] { "store", "first", "second" }.Select(name => Root(sandbox.Resolve(name)));
        var scope = (await new ScanRootResolver(Files).ResolveForScanAsync(paths, [], default)).Value!;
        var result = await RunAsync(scope);
        var group = Assert.Single(result.Discovery.LogicalProjects);
        Assert.Equal(2, group.WorkingCopies.Length);
        Assert.All(group.WorkingCopies, copy => Assert.True(copy.Linked));
        Assert.Single(result.Discovery.Relationships.Where(link => link.Relationship == DiscoveryRelationship.SharedGitDirectory));
    }

    [Fact]
    public async Task CancellationDuringInventoryRetainsBytesAlreadyMeasured()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("file.txt", "data");
        using var cancellation = new CancellationTokenSource();
        var scope = (await new ScanRootResolver(Files).ResolveForScanAsync([Root(sandbox.Root)], [], default)).Value!;
        var reader = new CancelAfterFirstChild(cancellation);
        var result = await new ScanSessionRunner(reader).RunAsync(scope, EcosystemProviderCatalog.Create(scope).Value!,
            cancellationToken: cancellation.Token);
        Assert.Equal(ScanStatus.Cancelled, result.Status);
        Assert.Equal(4, result.Storage!.UniqueLogicalBytes);
        Assert.Equal(1, result.Storage.FileEntries);
    }

    [Fact]
    public async Task RejectingASuggestionPreservesAnIndependentBoundaryCorrection()
    {
        using var sandbox = new TempSandbox();
        var root = sandbox.CreateDirectory("workspace");
        var folder = sandbox.CreateDirectory("workspace/manual");
        var state = sandbox.CreateDirectory("state");
        var store = new SqliteStore(state);
        Assert.True((await store.SaveDiscoveryOverrideAsync(new(folder, DiscoveryCorrection.ProjectRoot))).IsSuccess);
        Assert.True((await store.SaveDiscoveryOverrideAsync(new(folder, DiscoveryCorrection.RejectSuggestion))).IsSuccess);
        var options = (await new SqliteStore(state).ReadDiscoveryPreferencesAsync()).Value!;
        Assert.Equal(2, options.Overrides.Length);
        var result = await ScanAsync(root, options with { SuggestionEngine = new ConstantFolderModel() });
        Assert.Equal(folder, Assert.Single(result.Discovery.Projects).Path);
        Assert.DoesNotContain(result.SampleReferences, sample => sample.Path == folder);
        Assert.True((await store.RemoveDiscoveryOverrideAsync(folder)).IsSuccess);
        Assert.Empty((await store.ReadDiscoveryPreferencesAsync()).Value!.Overrides);
    }

    private static void MakeGit(TempSandbox sandbox, string path)
    {
        sandbox.CreateDirectory($"{path}/.git/objects");
        sandbox.CreateDirectory($"{path}/.git/refs");
        sandbox.WriteFile($"{path}/.git/HEAD", "ref: refs/heads/main\n");
    }

    private static ScanRoot Root(string path) => new(Guid.NewGuid(), path, DateTimeOffset.UtcNow);

    private static async Task<ScanRunResult> ScanAsync(string path, DiscoveryOptions? options = null, CancellationToken token = default)
    {
        var scope = (await new ScanRootResolver(Files).ResolveForScanAsync([Root(path)], [], token)).Value!;
        return await RunAsync(scope, options, token);
    }

    private static Task<ScanRunResult> RunAsync(ScanScope scope, DiscoveryOptions? options = null, CancellationToken token = default) =>
        new ScanSessionRunner(Files).RunWithDiscoveryAsync(scope, EcosystemProviderCatalog.Create(scope).Value!, options ?? new(), cancellationToken: token);

    private sealed class CancelModel(CancellationTokenSource cancellation) : IFolderSuggestionEngine
    {
        public string ModelVersion => "cancel-fixture";
        public FolderPrediction? Predict(ImmutableArray<float> features) { cancellation.Cancel(); return null; }
    }

    private sealed class RelationshipModel(float score) : IRelationshipSuggestionEngine
    {
        public float MinimumScore => .8f;
        public float? Score(RelationshipFeatures features) => features.SharedTechnology ? score : null;
    }

    private sealed class ConstantFolderModel : IFolderSuggestionEngine
    {
        public string ModelVersion => "fixture";
        public FolderPrediction? Predict(ImmutableArray<float> features) => new(FolderClassification.Unknown, .9f, .8f);
    }

    private sealed class CancelAfterFirstChild(CancellationTokenSource cancellation) : IReadOnlyFileSystem
    {
        public async IAsyncEnumerable<Outcome<FileSystemEntry>> EnumerateChildrenAsync(string directoryPath,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token)
        {
            await foreach (var child in Files.EnumerateChildrenAsync(directoryPath, token))
            {
                yield return child;
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
            }
        }

        public ValueTask<Outcome<FileSystemEntry>> GetEntryAsync(string path, CancellationToken token) => Files.GetEntryAsync(path, token);
        public ValueTask<Outcome<string>> ReadTextAsync(string path, int maxBytes, CancellationToken token) => Files.ReadTextAsync(path, maxBytes, token);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string newPath, string existingPath, IntPtr securityAttributes);
}
