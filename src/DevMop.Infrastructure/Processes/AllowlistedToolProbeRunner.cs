using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using DevMop.Application.Analysis;
using DevMop.Application.Contracts;
using DevMop.Application.Safety;

namespace DevMop.Infrastructure.Processes;

public sealed record TrustedToolInstallation(string Root, string Executable, string? Script = null);

/// <summary>Runs fixed diagnostic commands using reviewed installation paths and argument lists.</summary>
public sealed class AllowlistedToolProbeRunner : IToolProbeRunner
{
    private const int MaximumOutputCharacters = 32 * 1024;
    private static readonly string[] InheritedVariables =
    [
        "SystemRoot", "WINDIR", "USERPROFILE", "LOCALAPPDATA", "APPDATA", "HOMEDRIVE", "HOMEPATH",
        "ProgramFiles", "TEMP", "TMP", "NUGET_PACKAGES", "NUGET_HTTP_CACHE_PATH", "NUGET_SCRATCH",
        "PIP_CACHE_DIR", "npm_config_cache", "PNPM_HOME", "XDG_DATA_HOME"
    ];
    private readonly ImmutableDictionary<ToolProbe, TrustedToolInstallation> _installations;
    private readonly ICleanupIdentityReader _reader;
    private readonly string _workingDirectory;
    private readonly TimeSpan _timeout;

    public AllowlistedToolProbeRunner(IReadOnlyDictionary<ToolProbe, TrustedToolInstallation> installations,
        ICleanupIdentityReader reader, string workingDirectory, TimeSpan? timeout = null)
    {
        _installations = installations.ToImmutableDictionary();
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _workingDirectory = Path.GetFullPath(workingDirectory);
        _timeout = timeout ?? TimeSpan.FromSeconds(10);
        if (_timeout <= TimeSpan.Zero || _timeout > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(timeout));
    }

    public async ValueTask<Outcome<ToolProbeOutput>> RunAsync(ToolProbe probe, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Enum.IsDefined(probe)) return Outcome<ToolProbeOutput>.Failure(ApplicationErrorCode.InvalidInput);
        if (!_installations.TryGetValue(probe, out var installation))
            return Outcome<ToolProbeOutput>.Failure(ApplicationErrorCode.Unsupported);

        var allowed = CleanupPathBoundary.Create([installation.Root], cancellationToken);
        if (!allowed.IsSuccess) return Outcome<ToolProbeOutput>.Failure(allowed.Error!.Code);

        var executable = await VerifyAsync(allowed.Value!, installation.Executable,
            probe switch
            {
                ToolProbe.NuGetLocations => "dotnet.exe",
                ToolProbe.PipCacheDirectory => "python.exe",
                _ => "node.exe"
            }, cancellationToken);
        if (!executable.IsSuccess) return Outcome<ToolProbeOutput>.Failure(executable.Error!.Code);

        string[] arguments;
        if (probe is ToolProbe.NpmCacheDirectory or ToolProbe.PnpmStoreDirectory)
        {
            var script = await VerifyAsync(allowed.Value!, installation.Script,
                probe == ToolProbe.NpmCacheDirectory ? "npm-cli.js" : "pnpm.cjs", cancellationToken);
            if (!script.IsSuccess) return Outcome<ToolProbeOutput>.Failure(script.Error!.Code);
            arguments = probe == ToolProbe.NpmCacheDirectory
                ? [script.Value!, "config", "get", "cache"]
                : [script.Value!, "store", "path"];
        }
        else if (installation.Script is not null)
        {
            return Outcome<ToolProbeOutput>.Failure(ApplicationErrorCode.InvalidInput);
        }
        else
        {
            arguments = probe == ToolProbe.NuGetLocations
                ? ["nuget", "locals", "all", "--list"]
                : ["-I", "-m", "pip", "cache", "dir"];
        }

        var directory = await _reader.GetCanonicalEntryAsync(_workingDirectory, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!directory.IsSuccess) return Outcome<ToolProbeOutput>.Failure(directory.Error!.Code);
        if (directory.Value!.IsReparsePoint || directory.Value.Kind != FileSystemEntryKind.Directory ||
            !string.Equals(_workingDirectory, directory.Value.Path, StringComparison.OrdinalIgnoreCase))
            return Outcome<ToolProbeOutput>.Failure(ApplicationErrorCode.SafetyBlocked);

        return await RunProcessAsync(executable.Value!, arguments, cancellationToken);
    }

    private async ValueTask<Outcome<string>> VerifyAsync(CleanupPathBoundary allowed, string? path, string name,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase))
            return Outcome<string>.Failure(ApplicationErrorCode.SafetyBlocked);
        var scoped = allowed.Validate(path!, cancellationToken);
        if (!scoped.IsSuccess) return Outcome<string>.Failure(scoped.Error!.Code);
        var capture = await new CleanupIdentityValidator(_reader).CaptureAsync(scoped.Value!, cancellationToken);
        if (!capture.IsSuccess) return Outcome<string>.Failure(capture.Error!.Code);
        return capture.Value!.Entry.Kind == FileSystemEntryKind.File
            ? Outcome<string>.Success(capture.Value.Entry.Path)
            : Outcome<string>.Failure(ApplicationErrorCode.SafetyBlocked);
    }

    private async ValueTask<Outcome<ToolProbeOutput>> RunProcessAsync(string executable, string[] arguments,
        CancellationToken cancellationToken)
    {
        var launch = new ProcessStartInfo(executable)
        {
            WorkingDirectory = _workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) launch.ArgumentList.Add(argument);
        launch.Environment.Clear();
        foreach (var key in InheritedVariables)
            if (Environment.GetEnvironmentVariable(key) is { } value) launch.Environment[key] = value;
        launch.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        launch.Environment["DOTNET_NOLOGO"] = "1";
        launch.Environment["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1";
        launch.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en-US";
        launch.Environment["PIP_DISABLE_PIP_VERSION_CHECK"] = "1";
        launch.Environment["NO_COLOR"] = "1";
        cancellationToken.ThrowIfCancellationRequested();

        using var process = new Process { StartInfo = launch };
        try
        {
            if (!process.Start()) return Outcome<ToolProbeOutput>.Failure(ApplicationErrorCode.Unavailable);
        }
        catch (Win32Exception error)
        {
            return Outcome<ToolProbeOutput>.Failure(error.NativeErrorCode == 5
                ? ApplicationErrorCode.AccessDenied : ApplicationErrorCode.Unavailable);
        }

        using var bounded = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        bounded.CancelAfter(_timeout);
        using var stop = bounded.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        });
        try
        {
            var text = DrainAsync(process.StandardOutput, keep: true, bounded);
            var errors = DrainAsync(process.StandardError, keep: false, bounded);
            await Task.WhenAll(text, errors, process.WaitForExitAsync(bounded.Token));
            cancellationToken.ThrowIfCancellationRequested();
            return process.ExitCode == 0 && !bounded.IsCancellationRequested
                ? Outcome<ToolProbeOutput>.Success(new ToolProbeOutput(await text))
                : Outcome<ToolProbeOutput>.Failure(ApplicationErrorCode.Unavailable);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Outcome<ToolProbeOutput>.Failure(ApplicationErrorCode.Unavailable);
        }
        catch (IOException)
        {
            bounded.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return Outcome<ToolProbeOutput>.Failure(ApplicationErrorCode.IoFailure);
        }
        finally
        {
            if (bounded.IsCancellationRequested)
            {
                await stop.DisposeAsync();
                await AwaitTerminationAsync(process);
            }
        }
    }

    private static async Task AwaitTerminationAsync(Process process)
    {
        // Windows releases the executable image after the process exits, which can lag behind Kill.
        using var gracePeriod = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync(gracePeriod.Token);
        }
        catch (Exception error) when (error is OperationCanceledException or Win32Exception or InvalidOperationException) { }
    }

    private static async Task<string> DrainAsync(StreamReader reader, bool keep, CancellationTokenSource bounded)
    {
        var buffer = new char[2048];
        var text = new StringBuilder();
        int total = 0;
        while (true)
        {
            int read = await reader.ReadAsync(buffer, bounded.Token);
            if (read == 0) return text.ToString();
            total += read;
            if (total > MaximumOutputCharacters)
            {
                bounded.Cancel();
                bounded.Token.ThrowIfCancellationRequested();
            }
            if (keep) text.Append(buffer, 0, read);
        }
    }
}
