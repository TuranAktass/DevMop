using System.Text.Json;
using DevMop.Application.Contracts;

namespace DevMop.Infrastructure.LocalData;

public sealed class LocalSettingsStore : ISettingsStore
{
    private readonly string _directory;
    private readonly string _settingsPath;

    public LocalSettingsStore(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Directory is required.", nameof(directory));
        _directory = Path.GetFullPath(directory);
        _settingsPath = Path.Combine(_directory, "settings.json");
    }

    public async ValueTask<Outcome<AppSettings>> LoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (!File.Exists(_settingsPath)) return Outcome<AppSettings>.Success(new AppSettings());
            if ((File.GetAttributes(_settingsPath) & FileAttributes.ReparsePoint) != 0)
                return Outcome<AppSettings>.Failure(ApplicationErrorCode.SafetyBlocked);
            await using var stream = new FileStream(_settingsPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var settings = await JsonSerializer.DeserializeAsync<AppSettings>(stream, cancellationToken: cancellationToken);
            return settings is null
                ? Outcome<AppSettings>.Failure(ApplicationErrorCode.InvalidInput)
                : Outcome<AppSettings>.Success(settings);
        }
        catch (OperationCanceledException) { throw; }
        catch (JsonException) { return Outcome<AppSettings>.Failure(ApplicationErrorCode.InvalidInput); }
        catch (ArgumentException) { return Outcome<AppSettings>.Failure(ApplicationErrorCode.InvalidInput); }
        catch (UnauthorizedAccessException) { return Outcome<AppSettings>.Failure(ApplicationErrorCode.AccessDenied); }
        catch (IOException) { return Outcome<AppSettings>.Failure(ApplicationErrorCode.IoFailure); }
    }

    public async ValueTask<Outcome<AppSettings>> SaveAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        cancellationToken.ThrowIfCancellationRequested();
        string? temporaryPath = null;
        try
        {
            Directory.CreateDirectory(_directory);
            if (File.Exists(_settingsPath) && (File.GetAttributes(_settingsPath) & FileAttributes.ReparsePoint) != 0)
                return Outcome<AppSettings>.Failure(ApplicationErrorCode.SafetyBlocked);
            temporaryPath = Path.Combine(_directory, $"settings-{Guid.NewGuid():N}.tmp");
            await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write,
                FileShare.None, 4096, FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, settings, cancellationToken: cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporaryPath, _settingsPath, overwrite: true);
            temporaryPath = null;
            return Outcome<AppSettings>.Success(settings);
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException) { return Outcome<AppSettings>.Failure(ApplicationErrorCode.AccessDenied); }
        catch (IOException) { return Outcome<AppSettings>.Failure(ApplicationErrorCode.IoFailure); }
        finally
        {
            if (temporaryPath is not null)
            {
                try { File.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
