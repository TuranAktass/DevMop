using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace DevMop.Providers;

public sealed class FlutterProvider(ScanScope scope) : IEcosystemProvider
{
    private const int MaximumPubspecBytes = 64 * 1024;
    private static readonly ImmutableArray<string> OutputDirectories = ["build", ".dart_tool"];
    private readonly ScanScope _scope = scope ?? throw new ArgumentNullException(nameof(scope));

    public string Id => "flutter";

    public async ValueTask<Outcome<DetectionResult>> DetectAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        var resolver = new ProjectPathResolver(_scope, fileSystem);
        var opened = await resolver.OpenProjectAsync(project, cancellationToken);
        if (!opened.IsSuccess) return Outcome<DetectionResult>.Failure(opened.Error!.Code);
        var pubspec = await resolver.ResolveAsync(project, "pubspec.yaml", FileSystemEntryKind.File, cancellationToken);
        if (!pubspec.IsSuccess)
            return pubspec.Error!.Code == ApplicationErrorCode.MissingPath
                ? Outcome<DetectionResult>.Success(new DetectionResult(false, null))
                : Outcome<DetectionResult>.Failure(pubspec.Error.Code);

        var path = pubspec.Value!.Path;
        var content = await fileSystem.ReadTextAsync(path, MaximumPubspecBytes, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!content.IsSuccess) return Outcome<DetectionResult>.Failure(content.Error!.Code);

        try
        {
            using var reader = new StringReader(content.Value!.TrimStart('\uFEFF'));
            var yaml = new YamlStream();
            yaml.Load(new BoundedParser(reader, cancellationToken));
            if (yaml.Documents.Count != 1 || yaml.Documents[0].RootNode is not YamlMappingNode root)
                return Outcome<DetectionResult>.Failure(ApplicationErrorCode.InvalidInput);

            bool isFlutter = DeclaresSdk(root, "dependencies", "flutter") ||
                DeclaresSdk(root, "dev_dependencies", "flutter_test");
            return Outcome<DetectionResult>.Success(isFlutter
                ? new DetectionResult(true, new DetectionEvidence(path, "Flutter SDK dependency"))
                : new DetectionResult(false, null));
        }
        catch (YamlException)
        {
            return Outcome<DetectionResult>.Failure(ApplicationErrorCode.InvalidInput);
        }
    }

    public async IAsyncEnumerable<Outcome<ArtifactProposal>> DiscoverArtifactsAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var detection = await DetectAsync(project, fileSystem, cancellationToken);
        if (!detection.IsSuccess)
        {
            yield return Outcome<ArtifactProposal>.Failure(detection.Error!.Code);
            yield break;
        }
        if (!detection.Value!.IsMatch) yield break;

        var resolver = new ProjectPathResolver(_scope, fileSystem);
        foreach (var name in OutputDirectories)
        {
            var result = await resolver.ResolveAsync(project, name, FileSystemEntryKind.Directory, cancellationToken);
            if (!result.IsSuccess)
            {
                if (result.Error!.Code != ApplicationErrorCode.MissingPath)
                    yield return Outcome<ArtifactProposal>.Failure(result.Error.Code);
                continue;
            }

            var entry = result.Value!;
            yield return entry.Fingerprint is { } fingerprint
                ? Outcome<ArtifactProposal>.Success(new ArtifactProposal(project.Id, entry.Path,
                    name == "build" ? ArtifactKind.BuildOutput : ArtifactKind.ToolCache, Recoverability.Regenerable,
                    entry.Size, null, RiskLevel.Medium, detection.Value.Evidence!, fingerprint))
                : Outcome<ArtifactProposal>.Failure(ApplicationErrorCode.Unavailable);
        }
    }

    public async ValueTask<Outcome<RestoreRecipeProposal>> CreateRestoreRecipeAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var detection = await DetectAsync(project, fileSystem, cancellationToken);
        if (!detection.IsSuccess) return Outcome<RestoreRecipeProposal>.Failure(detection.Error!.Code);
        if (!detection.Value!.IsMatch) return Outcome<RestoreRecipeProposal>.Failure(ApplicationErrorCode.Unsupported);
        return Outcome<RestoreRecipeProposal>.Success(new RestoreRecipeProposal(RecoveryRecipeKind.Manual, true,
            "Use the project's Flutter SDK to resolve dependencies and rebuild."));
    }

    private static bool DeclaresSdk(YamlMappingNode root, string section, string dependency) =>
        root.Children.TryGetValue(new YamlScalarNode(section), out var dependencies) && dependencies is YamlMappingNode map &&
        map.Children.TryGetValue(new YamlScalarNode(dependency), out var package) && package is YamlMappingNode definition &&
        definition.Children.TryGetValue(new YamlScalarNode("sdk"), out var sdk) &&
        sdk is YamlScalarNode { Value: "flutter" };

    private sealed class BoundedParser(TextReader reader, CancellationToken cancellationToken) : IParser
    {
        private const int MaximumDepth = 32;
        private readonly Parser _parser = new(reader);
        private int _depth;

        public ParsingEvent? Current => _parser.Current;

        public bool MoveNext()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_parser.MoveNext()) return false;
            _depth += _parser.Current!.NestingIncrease;
            if (_depth > MaximumDepth || _parser.Current is AnchorAlias)
                throw new YamlException("Pubspec exceeds the supported nesting or uses an alias.");
            return true;
        }
    }
}
