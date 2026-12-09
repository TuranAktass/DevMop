using System.Text.Json;
using System.Text.Json.Serialization;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Infrastructure.Persistence;

namespace DevMop.Cli;

internal static class DiscoverySettingsCommand
{
    internal static async Task<int> RunAsync(SqliteStore store, string[] args, TextWriter output, CancellationToken token)
    {
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };
        if (args is ["discovery", "list"])
        {
            var saved = await store.ReadDiscoveryPreferencesAsync(token);
            await output.WriteLineAsync(JsonSerializer.Serialize(saved, json));
            return saved.IsSuccess ? 0 : 1;
        }

        Outcome<bool> result;
        if (args is ["discovery", "mode", var path, var modeText] && Enum.TryParse<DiscoveryMode>(modeText, true, out var mode))
            result = await store.SaveDiscoveryModeAsync(path, mode, token);
        else if (args is ["discovery", "clear", var correctionPath])
            result = await store.RemoveDiscoveryOverrideAsync(correctionPath, token);
        else if (args is ["discovery", "correct", var source, var correctionText, ..] && args.Length is 4 or 5 &&
            Enum.TryParse<DiscoveryCorrection>(correctionText, true, out var correction))
            result = await store.SaveDiscoveryOverrideAsync(new(source, correction, args.Length == 5 ? args[4] : null), token);
        else result = Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);

        await output.WriteLineAsync(JsonSerializer.Serialize(result, json));
        return result.IsSuccess ? 0 : result.Error!.Code == ApplicationErrorCode.InvalidInput ? 2 : 1;
    }
}
