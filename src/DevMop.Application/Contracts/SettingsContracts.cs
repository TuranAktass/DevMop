namespace DevMop.Application.Contracts;

public sealed record AppSettings
{
    public const long DefaultLargeFileThresholdBytes = 100L * 1024 * 1024;
    public long LargeFileThresholdBytes { get; }

    public AppSettings(long largeFileThresholdBytes = DefaultLargeFileThresholdBytes)
    {
        if (largeFileThresholdBytes <= 0) throw new ArgumentOutOfRangeException(nameof(largeFileThresholdBytes));
        LargeFileThresholdBytes = largeFileThresholdBytes;
    }
}

public interface ISettingsStore
{
    ValueTask<Outcome<AppSettings>> LoadAsync(CancellationToken cancellationToken);
    ValueTask<Outcome<AppSettings>> SaveAsync(AppSettings settings, CancellationToken cancellationToken);
}

public enum AppEventCode
{
    ScanStarted,
    ScanCompleted,
    ScanFailed,
    PlanProposed,
    PlanBlocked,
    OperationStarted,
    OperationCompleted,
    OperationFailed,
    RecoveryFailed
}

// No free-form message, path, token, exception or object payload is accepted by this port.
public interface IAppEventLog
{
    ValueTask<Outcome<bool>> WriteAsync(AppEventCode eventCode, ApplicationErrorCode? errorCode,
        DateTimeOffset timestamp, CancellationToken cancellationToken);
}
