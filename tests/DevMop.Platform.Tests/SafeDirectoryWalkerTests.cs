using System.Runtime.CompilerServices;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;
using DevMop.Domain;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

public sealed class SafeDirectoryWalkerTests
{
    [Fact]
    public async Task JunctionEscapeFixtureIsNeverEntered()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var outside = new TempSandbox();
        var outsideFile = outside.WriteFile("outside-secret.txt", "secret");
        using var root = new TempSandbox();
        root.WriteFile("inside.txt", "inside");
        var link = WindowsJunctionFixture.Create(root, "escape-junction", outside);

        var records = await CollectAsync(new SafeDirectoryWalker(new WindowsFileSystemReader())
            .WalkAsync(root.Root, cancellationToken: CancellationToken.None));
        Assert.Contains(records, record => record.Entry?.Path.EndsWith("inside.txt", StringComparison.OrdinalIgnoreCase) == true);
        Assert.Contains(records, record => record.Path == link && record.ErrorCode == ApplicationErrorCode.SafetyBlocked);
        Assert.DoesNotContain(records, record => record.Entry?.Path.StartsWith(outside.Root, StringComparison.OrdinalIgnoreCase) == true);
        root.Dispose();
        Assert.True(File.Exists(outsideFile));
    }

    [Fact]
    public async Task RepeatedDirectoryIdentityIsSkipped()
    {
        using var sandbox = new TempSandbox();
        var root = Entry(sandbox.Root, FileSystemEntryKind.Directory, "root");
        var repeated = Entry(sandbox.Resolve("alias"), FileSystemEntryKind.Directory, "root");
        var fake = new FakeFileSystem(root, new Dictionary<string, FileSystemEntry[]> {
            [root.Path] = [repeated]
        });
        var records = await CollectAsync(new SafeDirectoryWalker(fake).WalkAsync(root.Path));
        Assert.Single(records);
        Assert.Equal(ApplicationErrorCode.Conflict, records[0].ErrorCode);
    }

    [Fact]
    public async Task ProviderEntryOutsideRootIsBlocked()
    {
        using var sandbox = new TempSandbox();
        var root = Entry(sandbox.Root, FileSystemEntryKind.Directory, "root");
        var escape = Entry(Path.Combine(Path.GetTempPath(), "outside.txt"), FileSystemEntryKind.File, "outside");
        var fake = new FakeFileSystem(root, new Dictionary<string, FileSystemEntry[]> {
            [root.Path] = [escape]
        });
        var records = await CollectAsync(new SafeDirectoryWalker(fake).WalkAsync(root.Path));
        Assert.Single(records);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, records[0].ErrorCode);
    }

    [Fact]
    public async Task DepthLimitStopsDescentWithWarning()
    {
        using var sandbox = new TempSandbox();
        var root = Entry(sandbox.Root, FileSystemEntryKind.Directory, "root");
        var nested = Entry(sandbox.Resolve("nested"), FileSystemEntryKind.Directory, "nested");
        var fake = new FakeFileSystem(root, new Dictionary<string, FileSystemEntry[]> {
            [root.Path] = [nested]
        });
        var records = await CollectAsync(new SafeDirectoryWalker(fake)
            .WalkAsync(root.Path, new WalkLimits(maxDepth: 1)));
        Assert.Single(records);
        Assert.Equal(ApplicationErrorCode.Unavailable, records[0].ErrorCode);
    }

    [Fact]
    public async Task CancellationStopsTraversal()
    {
        using var sandbox = new TempSandbox();
        var root = Entry(sandbox.Root, FileSystemEntryKind.Directory, "root");
        var first = Entry(sandbox.Resolve("first.txt"), FileSystemEntryKind.File, "first");
        var second = Entry(sandbox.Resolve("second.txt"), FileSystemEntryKind.File, "second");
        var fake = new FakeFileSystem(root, new Dictionary<string, FileSystemEntry[]> {
            [root.Path] = [first, second]
        });
        using var cancellation = new CancellationTokenSource();
        await using var iterator = new SafeDirectoryWalker(fake).WalkAsync(root.Path,
            cancellationToken: cancellation.Token).GetAsyncEnumerator();
        Assert.True(await iterator.MoveNextAsync());
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await iterator.MoveNextAsync());
    }

    private static FileSystemEntry Entry(string path, FileSystemEntryKind kind, string identity) =>
        new(path, kind, false, new StorageSize(0, null),
            new FileFingerprint(identity, 0, DateTimeOffset.UtcNow));

    private static async Task<List<WalkRecord>> CollectAsync(IAsyncEnumerable<WalkRecord> source)
    {
        var records = new List<WalkRecord>();
        await foreach (var record in source) records.Add(record);
        return records;
    }

    private sealed class FakeFileSystem(FileSystemEntry root,
        IReadOnlyDictionary<string, FileSystemEntry[]> children) : IReadOnlyFileSystem
    {
        public ValueTask<Outcome<FileSystemEntry>> GetEntryAsync(string path, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(path == root.Path
                ? Outcome<FileSystemEntry>.Success(root)
                : Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.MissingPath));
        }

        public async IAsyncEnumerable<Outcome<FileSystemEntry>> EnumerateChildrenAsync(string directoryPath,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (var entry in children.GetValueOrDefault(directoryPath) ?? [])
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return Outcome<FileSystemEntry>.Success(entry);
                await Task.Yield();
            }
        }

        public ValueTask<Outcome<string>> ReadTextAsync(string path, int maxBytes,
            CancellationToken cancellationToken) =>
            ValueTask.FromResult(Outcome<string>.Failure(ApplicationErrorCode.Unsupported));
    }
}
