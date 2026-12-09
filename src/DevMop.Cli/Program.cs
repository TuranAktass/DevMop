using DevMop.Cli;
using DevMop.Infrastructure.LocalData;
using DevMop.Infrastructure.Persistence;
using DevMop.Infrastructure.Processes;
using DevMop.Platform.Windows;
using DevMop.Providers.Recovery;

using var cancellation = new CancellationTokenSource();
ConsoleCancelEventHandler onCancel = (_, args) =>
{
    args.Cancel = true;
    cancellation.Cancel();
};
Console.CancelKeyPress += onCancel;
try
{
    var fileSystem = new WindowsFileSystemReader();
    if (args is ["cleanup", ..])
        return await new CleanupCommand(fileSystem, AppDataDirectory.GetDefaultPath(), cacheProbes:
                GlobalCacheEnvironmentReader.CreateKnownWindowsProbes(fileSystem, AppContext.BaseDirectory))
            .RunAsync(args, Environment.CurrentDirectory, Console.Out, cancellation.Token);
    if (args is ["caches" or "large-files", ..])
        return await new CacheAnalysisCommand(fileSystem, GlobalCacheEnvironmentReader.Read(),
                GlobalCacheEnvironmentReader.CreateKnownWindowsProbes(fileSystem, AppContext.BaseDirectory))
            .RunAsync(args, Environment.CurrentDirectory, Console.Out, cancellation.Token);
    if (args is ["recovery" or "hibernate" or "restore" or "lifecycle", ..])
    {
        using var http = HuggingFaceClient.CreateHttpClient();
        var client = new HuggingFaceClient(http, () => Environment.GetEnvironmentVariable("HF_TOKEN"));
        var state = AppDataDirectory.GetDefaultPath();
        return args[0] == "recovery"
            ? await new RecoveryCommand(state, client).RunAsync(args, Console.Out, cancellation.Token)
            : await new LifecycleCommand(state, client).RunAsync(args, Console.Out, cancellation.Token);
    }
    var preferences = new SqliteStore(AppDataDirectory.GetDefaultPath());
    if (args is ["discovery", ..])
        return await DiscoverySettingsCommand.RunAsync(preferences, args, Console.Out, cancellation.Token);
    return await new ScanCommand(fileSystem, preferences)
        .RunAsync(args, Environment.CurrentDirectory, Console.Out, Console.Error, cancellation.Token);
}
finally
{
    Console.CancelKeyPress -= onCancel;
}
