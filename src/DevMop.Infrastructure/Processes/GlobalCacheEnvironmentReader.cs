using DevMop.Application.Analysis;
using DevMop.Application.Safety;

namespace DevMop.Infrastructure.Processes;

public static class GlobalCacheEnvironmentReader
{
    private static readonly string[] PathVariables =
    [
        "NUGET_PACKAGES", "NUGET_HTTP_CACHE_PATH", "NUGET_SCRATCH", "PIP_CACHE_DIR",
        "npm_config_cache", "npm_config_store_dir", "PNPM_HOME", "MAVEN_USER_HOME", "MAVEN_REPO_LOCAL",
        "GRADLE_USER_HOME", "PUB_CACHE", "HF_HUB_CACHE", "HF_HOME", "TORCH_HOME", "XDG_CACHE_HOME"
    ];

    public static GlobalCacheEnvironment Read()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in PathVariables)
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value) values.Add(name, value);
        return new GlobalCacheEnvironment(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Path.GetTempPath(),
            new Dictionary<string, string>(), values);
    }

    public static IToolProbeRunner CreateKnownWindowsProbes(ICleanupIdentityReader identities, string workingDirectory)
    {
        var installations = new Dictionary<ToolProbe, TrustedToolInstallation>();
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (OperatingSystem.IsWindows() && Path.IsPathFullyQualified(programFiles))
        {
            var dotnet = Path.Combine(programFiles, "dotnet");
            var node = Path.Combine(programFiles, "nodejs");
            installations.Add(ToolProbe.NuGetLocations, new TrustedToolInstallation(dotnet, Path.Combine(dotnet, "dotnet.exe")));
            installations.Add(ToolProbe.NpmCacheDirectory, new TrustedToolInstallation(node, Path.Combine(node, "node.exe"),
                Path.Combine(node, "node_modules", "npm", "bin", "npm-cli.js")));
        }
        return new AllowlistedToolProbeRunner(installations, identities, workingDirectory);
    }
}
