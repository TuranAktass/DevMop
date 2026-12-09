using System.Text.Json;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;

namespace DevMop.Providers;

internal sealed record NodeProject(string? ManifestPath, bool UsesNext);

internal static class NodeProjectReader
{
    private const int MaximumManifestBytes = 256 * 1024;

    public static async ValueTask<Outcome<NodeProject>> ReadAsync(ProjectDescriptor project, ProjectPathResolver resolver,
        IReadOnlyFileSystem fileSystem, CancellationToken cancellationToken)
    {
        var opened = await resolver.OpenProjectAsync(project, cancellationToken);
        if (!opened.IsSuccess) return Outcome<NodeProject>.Failure(opened.Error!.Code);
        var manifest = await resolver.ResolveAsync(project, "package.json", FileSystemEntryKind.File, cancellationToken);
        if (!manifest.IsSuccess)
            return manifest.Error!.Code == ApplicationErrorCode.MissingPath
                ? Outcome<NodeProject>.Success(new NodeProject(null, false))
                : Outcome<NodeProject>.Failure(manifest.Error.Code);

        var path = manifest.Value!.Path;
        var text = await fileSystem.ReadTextAsync(path, MaximumManifestBytes, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!text.IsSuccess) return Outcome<NodeProject>.Failure(text.Error!.Code);

        try
        {
            using var json = JsonDocument.Parse(text.Value!.TrimStart('\uFEFF'));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Outcome<NodeProject>.Failure(ApplicationErrorCode.InvalidInput);

            var usesNext = DeclaresNext(root, "dependencies") || DeclaresNext(root, "devDependencies") ||
                DeclaresNext(root, "optionalDependencies");
            return Outcome<NodeProject>.Success(new NodeProject(path, usesNext));
        }
        catch (JsonException)
        {
            return Outcome<NodeProject>.Failure(ApplicationErrorCode.InvalidInput);
        }
    }

    private static bool DeclaresNext(JsonElement root, string section) =>
        root.TryGetProperty(section, out var dependencies) && dependencies.ValueKind == JsonValueKind.Object &&
        dependencies.TryGetProperty("next", out var version) && version.ValueKind == JsonValueKind.String &&
        !string.IsNullOrWhiteSpace(version.GetString());
}
