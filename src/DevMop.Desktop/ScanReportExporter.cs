using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;

namespace DevMop.Desktop;

internal static class ScanReportExporter
{
    public static Task<Outcome<bool>> SaveAsync(DesktopScan scan, string path, CancellationToken cancellationToken) =>
        Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(path) || !Path.GetExtension(path).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);

            var stagingPath = Path.Combine(Path.GetDirectoryName(path)!, $".devmop-report-{Guid.NewGuid():N}.tmp");
            bool staged = false;
            try
            {
                if (File.Exists(path) || Directory.Exists(path))
                    return Outcome<bool>.Failure(ApplicationErrorCode.Conflict);

                await using (var output = new FileStream(stagingPath, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, bufferSize: 16 * 1024, useAsync: true))
                {
                    staged = true;
                    using var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
                    await WriteSummaryAsync(archive, scan, cancellationToken);
                    await WriteProjectsAsync(archive, scan, cancellationToken);
                    await using var diagnostics = archive.CreateEntry("diagnostics.json").Open();
                    await JsonSerializer.SerializeAsync(diagnostics, ScanDiagnostics.Create(scan.Scope, scan.Result,
                        assessments: scan.ArtifactAssessments),
                        new JsonSerializerOptions(JsonSerializerDefaults.Web)
                        {
                            Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
                        }, cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(stagingPath, path);
                staged = false;
                return Outcome<bool>.Success(true);
            }
            catch (UnauthorizedAccessException)
            {
                return Outcome<bool>.Failure(ApplicationErrorCode.AccessDenied);
            }
            catch (IOException) when (File.Exists(path) || Directory.Exists(path))
            {
                return Outcome<bool>.Failure(ApplicationErrorCode.Conflict);
            }
            catch (DirectoryNotFoundException)
            {
                return Outcome<bool>.Failure(ApplicationErrorCode.MissingPath);
            }
            catch (IOException)
            {
                return Outcome<bool>.Failure(ApplicationErrorCode.IoFailure);
            }
            catch (ArgumentException)
            {
                return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
            }
            finally
            {
                if (staged)
                {
                    try { File.Delete(stagingPath); }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
                }
            }
        }, cancellationToken);

    private static async Task WriteSummaryAsync(ZipArchive archive, DesktopScan scan, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(archive.CreateEntry("summary.txt").Open());
        var result = scan.Result;
        var storage = result.Storage;
        var summary = FormattableString.Invariant($"""
            DevMop scan report
            Exported at (UTC): {DateTimeOffset.UtcNow:O}
            Scan status: {result.Status}
            Projects: {result.Discovery.Projects.Length}
            Workspaces: {result.Discovery.Workspaces.Length}
            Artifact proposals: {result.Proposals.Length}
            Warnings: {result.Warnings.Length}
            File entries: {Number(storage?.FileEntries)}
            Logical bytes: {Number(storage?.LogicalBytes)}
            Unique logical bytes: {Number(storage?.UniqueLogicalBytes)}
            Allocated bytes: {Number(storage?.AllocatedBytes)}

            Scan folders: {scan.Scope.Roots.Length}
            """);
        await writer.WriteLineAsync(summary.AsMemory(), cancellationToken);

        if (!result.Warnings.IsEmpty)
        {
            await writer.WriteLineAsync("\nWarnings by type:".AsMemory(), cancellationToken);
            foreach (var warning in result.Warnings.GroupBy(item => item.Code).OrderBy(group => group.Key))
                await writer.WriteLineAsync(FormattableString.Invariant($"{warning.Key}: {warning.Count()}").AsMemory(),
                    cancellationToken);
        }
    }

    private static async Task WriteProjectsAsync(ZipArchive archive, DesktopScan scan, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(archive.CreateEntry("projects.csv").Open(), new UTF8Encoding(true))
        {
            NewLine = "\r\n"
        };
        await writer.WriteLineAsync("Project,Path,Workspace,Technologies,Artifact proposals,Project ID".AsMemory(),
            cancellationToken);

        var result = scan.Result;
        var workspaces = result.Discovery.Workspaces.ToDictionary(workspace => workspace.Id, workspace => workspace.Path);
        var technologies = result.Discovery.Technologies.ToLookup(technology => technology.ProjectId, technology => technology.Name);
        var proposals = result.Proposals.ToLookup(proposal => proposal.ProjectId);
        foreach (var project in result.Discovery.Projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var detected = string.Join("; ", technologies[project.Id].Distinct(StringComparer.OrdinalIgnoreCase));
            var row = string.Join(',', CsvText(project.DisplayName), CsvText(Relative(project.Path)),
                CsvText(Relative(workspaces.GetValueOrDefault(project.WorkspaceId, ""))), CsvText(detected),
                Number(proposals[project.Id].Count()), project.Id.ToString("D"));
            await writer.WriteLineAsync(row.AsMemory(), cancellationToken);
        }

        string Relative(string path)
        {
            for (int i = 0; i < scan.Scope.Roots.Length; i++)
            {
                var relative = Path.GetRelativePath(scan.Scope.Roots[i].Path, path.Length == 0 ? scan.Scope.Roots[i].Path : path);
                if (!Path.IsPathRooted(relative) && relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    return $"root-{i + 1}/{relative}";
            }
            return "unavailable";
        }
    }

    private static string Number(long? value) => value?.ToString(CultureInfo.InvariantCulture) ?? "Unknown";

    private static string CsvText(string value)
    {
        var trimmed = value.TrimStart();
        if (value.Length != 0 && (value[0] is '\t' or '\r' or '\n' ||
            (trimmed.Length != 0 && trimmed[0] is '=' or '+' or '-' or '@')))
            value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
