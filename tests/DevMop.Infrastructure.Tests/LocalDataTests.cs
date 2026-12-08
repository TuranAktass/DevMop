using DevMop.Application.Contracts;
using DevMop.Infrastructure.LocalData;
using DevMop.Testing;
using Xunit;

namespace DevMop.Infrastructure.Tests;

public sealed class LocalDataTests
{
    [Fact]
    public async Task MissingSettingsUseDefaultsAndSavedSettingsRoundTrip()
    {
        using var sandbox = new TempSandbox();
        var store = new LocalSettingsStore(sandbox.CreateDirectory("data"));
        var initial = await store.LoadAsync(CancellationToken.None);
        Assert.True(initial.IsSuccess);
        Assert.Equal(AppSettings.DefaultLargeFileThresholdBytes, initial.Value?.LargeFileThresholdBytes);

        var saved = await store.SaveAsync(new AppSettings(512), CancellationToken.None);
        Assert.True(saved.IsSuccess);
        var loaded = await store.LoadAsync(CancellationToken.None);
        Assert.Equal(512, loaded.Value?.LargeFileThresholdBytes);
    }

    [Fact]
    public async Task CorruptSettingsReturnTypedFailure()
    {
        using var sandbox = new TempSandbox();
        var directory = sandbox.CreateDirectory("data");
        sandbox.WriteFile("data/settings.json", "{not-json}");
        var outcome = await new LocalSettingsStore(directory).LoadAsync(CancellationToken.None);
        Assert.False(outcome.IsSuccess);
        Assert.Equal(ApplicationErrorCode.InvalidInput, outcome.Error?.Code);
    }

    [Fact]
    public void InvalidThresholdIsRejected() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new AppSettings(0));

    [Fact]
    public async Task CancellationStopsSettingsReadBeforeIo()
    {
        using var sandbox = new TempSandbox();
        var store = new LocalSettingsStore(sandbox.CreateDirectory("data"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await store.LoadAsync(cancellation.Token));
    }

    [Fact]
    public async Task CancelledSettingsWritePreservesExistingValue()
    {
        using var sandbox = new TempSandbox();
        var store = new LocalSettingsStore(sandbox.CreateDirectory("data"));
        Assert.True((await store.SaveAsync(new AppSettings(512), CancellationToken.None)).IsSuccess);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await store.SaveAsync(new AppSettings(1024), cancellation.Token));
        Assert.Equal(512, (await store.LoadAsync(CancellationToken.None)).Value?.LargeFileThresholdBytes);
    }

    [Fact]
    public async Task StructuredLogDoesNotPersistSecretFromDirectoryPath()
    {
        using var sandbox = new TempSandbox();
        const string secret = "token=fixture-secret";
        var directory = sandbox.CreateDirectory(secret);
        using var log = new LocalEventLog(directory);
        var outcome = await log.WriteAsync(AppEventCode.ScanFailed, ApplicationErrorCode.AccessDenied,
            DateTimeOffset.Now, CancellationToken.None);
        Assert.True(outcome.IsSuccess);
        var content = await File.ReadAllTextAsync(Path.Combine(directory, "events.jsonl"));
        Assert.DoesNotContain(secret, content, StringComparison.Ordinal);
        Assert.Contains("ScanFailed", content, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task LogHonorsCancellation()
    {
        using var sandbox = new TempSandbox();
        using var log = new LocalEventLog(sandbox.CreateDirectory("data"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await log.WriteAsync(AppEventCode.ScanStarted, null, DateTimeOffset.UtcNow, cancellation.Token));
    }
}
