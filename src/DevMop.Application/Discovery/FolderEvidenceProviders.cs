using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using DevMop.Application.Contracts;

namespace DevMop.Application.Discovery;

internal sealed class FolderEvidenceContext(IReadOnlyFileSystem files, Action<ScanIssue> issue)
{
    internal List<ComponentObservation> Components { get; } = [];
    internal List<ProjectLink> Links { get; } = [];
    internal List<WorkspacePattern> WorkspacePatterns { get; } = [];
    internal HashSet<string> Anchors { get; } = new(StringComparer.OrdinalIgnoreCase);

    internal void Component(ManifestObservation marker, string technology, bool buildUnit = true) =>
        Components.Add(new(marker, technology, buildUnit));

    internal void Link(ManifestObservation marker, string literal, DiscoveryRelationship relationship)
    {
        if (literal.Length is 0 or > 4096 || Path.IsPathRooted(literal) || literal.IndexOfAny([':', '$', '*', '?', ';', '%']) >= 0)
            return;
        try
        {
            var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(literal.Replace('\\', '/'), marker.Folder));
            Links.Add(new(marker.Path, path, relationship));
        }
        catch (Exception exception) when (exception is ArgumentException or IOException) { }
    }

    internal async ValueTask<string?> ReadAsync(ManifestObservation marker, CancellationToken token)
    {
        const int limit = 256 * 1024;
        if (marker.Length > limit)
        {
            Invalid(marker, "Manifest exceeds the discovery read limit");
            return null;
        }
        var boundary = await ScanRootResolver.ValidateDirectoryPathAsync(files, marker.Folder, token);
        if (boundary is { } error)
        {
            issue(new(marker.Path, error, ScanIssueKind.CoverageIncomplete, "Manifest ancestor unavailable"));
            return null;
        }
        var result = await files.ReadTextAsync(marker.Path, limit, token);
        if (result.IsSuccess) return result.Value!.TrimStart('\uFEFF');
        issue(new(marker.Path, result.Error!.Code, result.Error.Code == ApplicationErrorCode.InvalidInput
            ? ScanIssueKind.MetadataInvalid : ScanIssueKind.CoverageIncomplete, "Manifest could not be read"));
        return null;
    }

    internal void Invalid(ManifestObservation marker, string reason) =>
        issue(new(marker.Path, ApplicationErrorCode.InvalidInput, ScanIssueKind.MetadataInvalid, reason));

    internal async ValueTask<XElement?> XmlAsync(ManifestObservation marker, CancellationToken token)
    {
        var content = await ReadAsync(marker, token);
        if (content is null) return null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(content), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 256 * 1024
            });
            // Enforce depth before materializing a tree. Neither pass resolves imports or entities.
            while (reader.Read())
            {
                token.ThrowIfCancellationRequested();
                if (reader.Depth > 64) throw new XmlException();
            }
            return XElement.Parse(content);
        }
        catch (XmlException)
        {
            Invalid(marker, "Invalid or unsupported XML manifest");
            return null;
        }
    }
}

internal static class FolderEvidenceProviders
{
    internal static readonly IFolderEvidenceProvider[] All =
        [new DotNetFolderEvidence(), new NodeFolderEvidence(), new DartFolderEvidence(), new PythonFolderEvidence(), new JvmFolderEvidence()];
}

internal sealed partial class DotNetFolderEvidence : IFolderEvidenceProvider
{
    internal static bool IsBuildUnit(string name) => Path.GetExtension(name).ToLowerInvariant() is ".csproj" or ".fsproj" or ".vbproj";
    internal static bool IsSolution(string name) => Path.GetExtension(name).ToLowerInvariant() is ".sln" or ".slnx";
    internal static bool IsBuildConfig(string name) => name.ToLowerInvariant() is
        "directory.build.props" or "directory.build.targets" or "directory.packages.props";

    public bool Matches(string name) => IsBuildUnit(name) || IsSolution(name) || IsBuildConfig(name);

    public async ValueTask InspectAsync(FolderEvidenceContext context, ManifestObservation marker, CancellationToken token)
    {
        if (IsBuildConfig(marker.Name)) return;
        if (marker.Name.EndsWith(".sln", StringComparison.OrdinalIgnoreCase))
        {
            var contents = await context.ReadAsync(marker, token);
            if (contents is null) return;
            context.Anchors.Add(marker.Folder);
            foreach (Match match in SolutionProject().Matches(contents))
                if (IsBuildUnit(match.Groups[1].Value))
                    context.Link(marker, match.Groups[1].Value, DiscoveryRelationship.SolutionMembership);
            return;
        }

        var xml = await context.XmlAsync(marker, token);
        if (xml is null) return;
        if (IsSolution(marker.Name) && xml.Name.LocalName == "Solution")
        {
            context.Anchors.Add(marker.Folder);
            foreach (var item in xml.Descendants().Where(item => item.Name.LocalName == "Project"))
                if ((string?)item.Attribute("Path") is { } path && IsBuildUnit(path))
                    context.Link(marker, path, DiscoveryRelationship.SolutionMembership);
        }
        else if (xml.Name.LocalName == "Project")
        {
            context.Component(marker, ".NET");
            foreach (var item in xml.Descendants().Where(item => item.Name.LocalName == "ProjectReference" &&
                !item.AncestorsAndSelf().Any(node => node.Attribute("Condition") is not null ||
                    node.Name.LocalName is "Choose" or "Target")))
                if ((string?)item.Attribute("Include") is { } path && IsBuildUnit(path))
                    context.Link(marker, path, DiscoveryRelationship.ProjectReference);
        }
        else context.Invalid(marker, "Unexpected .NET manifest root element");
    }

    [GeneratedRegex("^Project\\(\"[^\"\\r\\n]+\"\\)\\s*=\\s*\"[^\"\\r\\n]*\",[ \\t]*\"([^\"\\r\\n]+)\",", RegexOptions.Multiline | RegexOptions.NonBacktracking)]
    private static partial Regex SolutionProject();
}

internal sealed class NodeFolderEvidence : IFolderEvidenceProvider
{
    public bool Matches(string name) => name.ToLowerInvariant() is "package.json" or "pnpm-workspace.yaml" or "lerna.json";

    public async ValueTask InspectAsync(FolderEvidenceContext context, ManifestObservation marker, CancellationToken token)
    {
        var content = await context.ReadAsync(marker, token);
        if (content is null) return;
        if (marker.Name.Equals("pnpm-workspace.yaml", StringComparison.OrdinalIgnoreCase))
        {
            var packages = false;
            foreach (var line in content.Split('\n'))
            {
                if (line.Trim() is "" || line.TrimStart().StartsWith('#')) continue;
                var value = line.Trim();
                if (!char.IsWhiteSpace(line[0]) && !value.StartsWith('-')) packages = value == "packages:";
                if (packages && value.StartsWith("- ", StringComparison.Ordinal))
                    AddPattern(value[2..].Trim().Trim('\'', '"'));
            }
            return;
        }

        try
        {
            using var json = JsonDocument.Parse(content, new JsonDocumentOptions { MaxDepth = 32 });
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
            if (marker.Name.Equals("package.json", StringComparison.OrdinalIgnoreCase))
            {
                var next = new[] { "dependencies", "devDependencies", "peerDependencies", "optionalDependencies" }.Any(key =>
                    root.TryGetProperty(key, out var dependencies) && dependencies.ValueKind == JsonValueKind.Object &&
                    dependencies.TryGetProperty("next", out var value) && value.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(value.GetString()));
                context.Component(marker, next ? "Next.js" : "Node");
                if (!root.TryGetProperty("workspaces", out var workspaces)) return;
                if (workspaces.ValueKind == JsonValueKind.Object && !workspaces.TryGetProperty("packages", out workspaces)) return;
                AddPatterns(workspaces);
            }
            else if (root.TryGetProperty("packages", out var packages)) AddPatterns(packages);
        }
        catch (JsonException) { context.Invalid(marker, "Invalid JSON manifest"); }

        void AddPatterns(JsonElement values)
        {
            if (values.ValueKind != JsonValueKind.Array) return;
            foreach (var item in values.EnumerateArray())
                if (item.ValueKind == JsonValueKind.String && item.GetString() is { } path) AddPattern(path);
        }

        void AddPattern(string value)
        {
            if (value.Length is > 0 and <= 512)
            {
                context.Anchors.Add(marker.Folder);
                context.WorkspacePatterns.Add(new(marker.Folder, value));
            }
        }
    }
}

internal sealed class DartFolderEvidence : IFolderEvidenceProvider
{
    public bool Matches(string name) => name.Equals("pubspec.yaml", StringComparison.OrdinalIgnoreCase);

    public async ValueTask InspectAsync(FolderEvidenceContext context, ManifestObservation marker, CancellationToken token)
    {
        var text = await context.ReadAsync(marker, token);
        if (text is null) return;
        var section = "";
        int dependencyIndent = 0;
        bool flutterDependency = false;
        bool flutter = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Split('#', 2)[0].TrimEnd();
            if (line.Length == 0) continue;
            int indent = line.Length - line.TrimStart(' ').Length;
            var parts = line.TrimStart().Split(':', 2);
            if (parts.Length != 2) continue;
            var key = parts[0].Trim().Trim('\'', '"');
            var value = parts[1].Trim();
            if (indent == 0) { section = key; flutterDependency = false; }
            if (section is not ("dependencies" or "dev_dependencies") || indent == 0) continue;
            if (flutterDependency && indent <= dependencyIndent) flutterDependency = false;
            if ((key == "flutter" && section == "dependencies") || (key == "flutter_test" && section == "dev_dependencies"))
            {
                flutterDependency = true;
                dependencyIndent = indent;
                flutter |= value.Replace(" ", "", StringComparison.Ordinal) is "{sdk:flutter}" or "{sdk:'flutter'}" or "{sdk:\"flutter\"}";
            }
            else if (flutterDependency && key == "sdk" && value.Trim('\'', '"') == "flutter") flutter = true;
        }
        context.Component(marker, flutter ? "Flutter" : "Dart");
    }
}

internal sealed class PythonFolderEvidence : IFolderEvidenceProvider
{
    public bool Matches(string name) => name.ToLowerInvariant() is "pyproject.toml" or "requirements.txt" or "setup.py" or "setup.cfg" or "pipfile";

    public ValueTask InspectAsync(FolderEvidenceContext context, ManifestObservation marker, CancellationToken token)
    {
        context.Component(marker, "Python");
        return ValueTask.CompletedTask;
    }
}

internal sealed partial class JvmFolderEvidence : IFolderEvidenceProvider
{
    public bool Matches(string name) => name.ToLowerInvariant() is
        "pom.xml" or "settings.gradle" or "settings.gradle.kts" or "build.gradle" or "build.gradle.kts" or "project.pbxproj";

    public async ValueTask InspectAsync(FolderEvidenceContext context, ManifestObservation marker, CancellationToken token)
    {
        switch (marker.Name.ToLowerInvariant())
        {
            case "pom.xml":
                var xml = await context.XmlAsync(marker, token);
                if (xml?.Name.LocalName != "project") return;
                context.Component(marker, "Maven");
                foreach (var module in xml.Elements().Where(item => item.Name.LocalName == "modules")
                    .Elements().Where(item => item.Name.LocalName == "module" && !item.HasElements))
                {
                    context.Anchors.Add(marker.Folder);
                    context.Link(marker, module.Value.Trim(), DiscoveryRelationship.WorkspaceMembership);
                }
                break;
            case "settings.gradle":
            case "settings.gradle.kts":
                context.Anchors.Add(marker.Folder);
                context.Component(marker, "Gradle", false);
                var content = await context.ReadAsync(marker, token);
                if (content is null || content.Contains("/*", StringComparison.Ordinal) ||
                    content.Contains("projectDir", StringComparison.Ordinal)) return;
                foreach (Match line in GradleInclude().Matches(content))
                    foreach (Match literal in GradleModule().Matches(line.Groups[1].Value))
                        context.Link(marker, literal.Groups[1].Value.Replace(':', '/'), DiscoveryRelationship.WorkspaceMembership);
                break;
            case "project.pbxproj":
                if (Path.GetFileName(marker.Folder).EndsWith(".xcodeproj", StringComparison.OrdinalIgnoreCase))
                    context.Component(marker, "Xcode");
                break;
            default:
                context.Component(marker, "Gradle");
                break;
        }
    }

    [GeneratedRegex("^[ \\t]*include[ \\t]*\\(?[ \\t]*((?:['\"]:[A-Za-z0-9_.:-]+['\"][ \\t]*,?[ \\t]*)+)[ \\t]*\\)?[ \\t]*\\r?$", RegexOptions.Multiline | RegexOptions.NonBacktracking)]
    private static partial Regex GradleInclude();

    [GeneratedRegex("['\"]:([A-Za-z0-9_.:-]+)['\"]", RegexOptions.NonBacktracking)]
    private static partial Regex GradleModule();
}
