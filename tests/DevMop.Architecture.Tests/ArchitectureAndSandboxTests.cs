using System.Xml.Linq;
using DevMop.Testing;
using Xunit;

namespace DevMop.Architecture.Tests;

public sealed class ArchitectureAndSandboxTests
{
    [Fact]
    public void ProductionProjectReferencesFollowLayerBoundaries()
    {
        var root = FindRepositoryRoot();
        var expected = new Dictionary<string, string[]>
        {
            ["DevMop.Domain"] = [],
            ["DevMop.Application"] = ["DevMop.Domain"],
            ["DevMop.Infrastructure"] = ["DevMop.Application"],
            ["DevMop.Providers"] = ["DevMop.Application"],
            ["DevMop.Platform"] = ["DevMop.Application"],
            ["DevMop.Desktop"] = ["DevMop.Application", "DevMop.Infrastructure", "DevMop.Platform", "DevMop.Providers"],
            ["DevMop.Cli"] = ["DevMop.Application", "DevMop.Infrastructure", "DevMop.Platform", "DevMop.Providers"]
        };

        foreach (var (project, references) in expected)
        {
            var path = Path.Combine(root, "src", project, project + ".csproj");
            var document = XDocument.Load(path);
            var actual = document.Descendants("ProjectReference")
                .Select(element => Path.GetFileNameWithoutExtension((string?)element.Attribute("Include")))
                .OrderBy(name => name).ToArray();
            Assert.Equal(references.OrderBy(name => name), actual);
            if (project == "DevMop.Domain") Assert.Empty(document.Descendants("PackageReference"));
        }
    }

    [Fact]
    public void SandboxRejectsTraversalAndAbsolutePaths()
    {
        using var sandbox = new TempSandbox();
        Assert.Throws<ArgumentException>(() => sandbox.Resolve("../outside"));
        Assert.Throws<ArgumentException>(() => sandbox.Resolve(Path.GetTempPath()));
        Assert.Throws<ArgumentException>(() => sandbox.Resolve(""));
    }

    [Fact]
    public void SandboxCleanupDoesNotTouchAnotherFixture()
    {
        using var other = new TempSandbox();
        var otherFile = other.WriteFile("keep.txt", "keep");
        var sandbox = new TempSandbox();
        var sandboxRoot = sandbox.Root;
        sandbox.WriteFile("nested/remove.txt", "remove");
        sandbox.Dispose();
        Assert.False(Directory.Exists(sandboxRoot));
        Assert.True(File.Exists(otherFile));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DevMop.sln"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new InvalidOperationException("Repository root could not be found.");
    }
}
