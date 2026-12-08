using System.Text.Json;
using System.Text.Json.Serialization;
using DevMop.Application.Contracts;

namespace DevMop.Infrastructure.LocalData;

public sealed class LocalEventLog : IAppEventLog, IDisposable
{
    private static readonly JsonSerializerOptions LogOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };
    private readonly string _directory;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public LocalEventLog(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("Directory is required.", nameof(directory));
        _directory = Path.GetFullPath(directory);
    }

    public async ValueTask<Outcome<bool>> WriteAsync(AppEventCode eventCode,
        ApplicationErrorCode? errorCode, DateTimeOffset timestamp, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(_directory);
            var path = Path.Combine(_directory, "events.jsonl");
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return Outcome<bool>.Failure(ApplicationErrorCode.SafetyBlocked);
            var entry = new LogEntry(timestamp.ToUniversalTime(), eventCode, errorCode);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(entry, LogOptions);
            var line = new byte[bytes.Length + 1];
            bytes.CopyTo(line, 0);
            line[^1] = (byte)'\n';
            await using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            await stream.WriteAsync(line, cancellationToken);
            await stream.FlushAsync(cancellationToken);
            return Outcome<bool>.Success(true);
        }
        catch (OperationCanceledException) { throw; }
        catch (UnauthorizedAccessException) { return Outcome<bool>.Failure(ApplicationErrorCode.AccessDenied); }
        catch (IOException) { return Outcome<bool>.Failure(ApplicationErrorCode.IoFailure); }
        finally { _gate.Release(); }
    }

    public void Dispose() => _gate.Dispose();

    private sealed record LogEntry(DateTimeOffset TimestampUtc, AppEventCode EventCode,
        ApplicationErrorCode? ErrorCode);
}
