namespace DevMop.Application.Contracts;

public enum ApplicationErrorCode
{
    MissingPath,
    AccessDenied,
    InvalidInput,
    Unsupported,
    Unavailable,
    StaleState,
    SafetyBlocked,
    Conflict,
    IoFailure
}

public sealed record ApplicationError(ApplicationErrorCode Code);

public sealed class Outcome<T>
{
    public bool IsSuccess { get; }
    public T? Value { get; }
    public ApplicationError? Error { get; }

    private Outcome(T? value, ApplicationError? error)
    {
        IsSuccess = error is null;
        Value = value;
        Error = error;
    }

    public static Outcome<T> Success(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return new Outcome<T>(value, null);
    }

    public static Outcome<T> Failure(ApplicationErrorCode code) =>
        new(default, new ApplicationError(code));
}
