using System.Runtime.CompilerServices;
using System.Xml;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;

namespace DevMop.Providers;

public sealed class MavenProvider(ScanScope scope) : IEcosystemProvider
{
    private const int MaximumPomBytes = 256 * 1024;
    private static readonly JvmOutputRule Target = new("target", ArtifactKind.BuildOutput,
        "target/maven-archiver/pom.properties", "target/maven-status/maven-compiler-plugin/compile/default-compile/createdFiles.lst");
    private readonly ScanScope _scope = scope ?? throw new ArgumentNullException(nameof(scope));

    public string Id => "maven";

    public async ValueTask<Outcome<DetectionResult>> DetectAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(fileSystem);
        var resolver = new ProjectPathResolver(_scope, fileSystem);
        var opened = await resolver.OpenProjectAsync(project, cancellationToken);
        if (!opened.IsSuccess) return Outcome<DetectionResult>.Failure(opened.Error!.Code);
        var pom = await resolver.ResolveAsync(project, "pom.xml", FileSystemEntryKind.File, cancellationToken);
        if (!pom.IsSuccess)
            return pom.Error!.Code == ApplicationErrorCode.MissingPath
                ? Outcome<DetectionResult>.Success(new DetectionResult(false, null))
                : Outcome<DetectionResult>.Failure(pom.Error.Code);

        var path = pom.Value!.Path;
        var text = await fileSystem.ReadTextAsync(path, MaximumPomBytes, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!text.IsSuccess) return Outcome<DetectionResult>.Failure(text.Error!.Code);
        try
        {
            using var input = new StringReader(text.Value!.TrimStart('\uFEFF'));
            using var xml = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumPomBytes
            });
            if (xml.MoveToContent() != XmlNodeType.Element || xml.LocalName != "project" ||
                xml.NamespaceURI is not ("" or "http://maven.apache.org/POM/4.0.0" or "http://maven.apache.org/POM/4.1.0"))
                return Outcome<DetectionResult>.Failure(ApplicationErrorCode.InvalidInput);
            while (xml.Read()) cancellationToken.ThrowIfCancellationRequested();

            return Outcome<DetectionResult>.Success(new DetectionResult(true, new DetectionEvidence(path, "Maven POM")));
        }
        catch (XmlException)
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

        var result = await JvmOutputRules.ResolveAsync(project, new ProjectPathResolver(_scope, fileSystem),
            Target, cancellationToken);
        if (result.IsSuccess || result.Error!.Code != ApplicationErrorCode.MissingPath)
            yield return result;
    }

    public async ValueTask<Outcome<RestoreRecipeProposal>> CreateRestoreRecipeAsync(ProjectDescriptor project,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var detection = await DetectAsync(project, fileSystem, cancellationToken);
        if (!detection.IsSuccess) return Outcome<RestoreRecipeProposal>.Failure(detection.Error!.Code);
        if (!detection.Value!.IsMatch) return Outcome<RestoreRecipeProposal>.Failure(ApplicationErrorCode.Unsupported);
        return Outcome<RestoreRecipeProposal>.Success(new RestoreRecipeProposal(RecoveryRecipeKind.Manual, true,
            "Rebuild the module with the project's Maven version and JDK."));
    }
}
