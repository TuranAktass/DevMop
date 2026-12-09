using DevMop.Application.Contracts;
using DevMop.Application.Lifecycle;
using DevMop.Application.Safety;

namespace DevMop.Platform.Windows;

public sealed record DependencyToolchainStatus(string Toolchain, bool Found, string Guidance);

public static class WindowsDependencyToolchains
{
    private static readonly Dictionary<string, string[]> Executables = new(StringComparer.OrdinalIgnoreCase)
    {
        [".NET"] = ["dotnet.exe"],
        ["Node"] = ["node.exe"],
        ["Python"] = ["python.exe"],
        ["Dart"] = ["dart.exe", "dart.bat", "flutter.bat"],
        ["Maven"] = ["java.exe"],
        ["Gradle"] = ["java.exe"]
    };

    public static async Task<IReadOnlyList<DependencyToolchainStatus>> CheckAsync(
        IEnumerable<DependencyRecipe> recipes, IEnumerable<string> searchDirectories,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var files = new WindowsFileSystemReader();
        var directories = searchDirectories.Take(64).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var results = new List<DependencyToolchainStatus>();
        foreach (var recipe in recipes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Executables.TryGetValue(recipe.Technology, out var names)) continue;
            var found = await FindAsync(files, directories, names, cancellationToken);
            var guidance = found
                ? $"Check the installed version of {recipe.Toolchain} against the reviewed project configuration."
                : $"Install or locate {recipe.Toolchain}, add its local bin directory to PATH, then follow the reviewed recipe.";
            results.Add(new DependencyToolchainStatus(recipe.Toolchain, found, guidance));
        }
        return results;
    }

    public static string[] SearchPath() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);

    private static async ValueTask<bool> FindAsync(WindowsFileSystemReader files, string[] directories,
        string[] names, CancellationToken cancellationToken)
    {
        var identities = new CleanupIdentityValidator(files);
        foreach (var directory in directories)
        {
            var boundary = CleanupPathBoundary.Create([directory], cancellationToken);
            if (!boundary.IsSuccess) continue;
            foreach (var name in names)
            {
                var path = boundary.Value!.Validate(Path.Combine(directory, name), cancellationToken);
                if (!path.IsSuccess) continue;
                var result = await identities.CaptureAsync(path.Value!, cancellationToken);
                if (result.Value is { Entry.Kind: FileSystemEntryKind.File }) return true;
            }
        }
        return false;
    }
}
