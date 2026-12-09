using DevMop.Application.Contracts;

namespace DevMop.Application.Analysis;

public enum ToolProbe { NuGetLocations, PipCacheDirectory, NpmCacheDirectory, PnpmStoreDirectory }

public sealed record ToolProbeOutput(string Text);

public interface IToolProbeRunner
{
    ValueTask<Outcome<ToolProbeOutput>> RunAsync(ToolProbe probe, CancellationToken cancellationToken = default);
}
