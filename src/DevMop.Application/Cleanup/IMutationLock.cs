using DevMop.Application.Contracts;

namespace DevMop.Application.Cleanup;

public interface IMutationLock
{
    ValueTask<Outcome<IAsyncDisposable>> AcquireAsync(CancellationToken cancellationToken = default);
}
