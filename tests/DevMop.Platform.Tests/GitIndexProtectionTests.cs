using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Platform.Windows;
using DevMop.Testing;
using Xunit;

namespace DevMop.Platform.Tests;

[Trait("Category", "Security")]
public sealed class GitIndexProtectionTests
{
    private static readonly WindowsFileSystemReader FileSystem = new();
    private static readonly GitIndexProtection Protection = new(FileSystem, FileSystem);

    [Fact]
    public async Task TrackedDescendantBlocksItsContainingDirectoryButNotSimilarPrefix()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("repo/out/keep.txt", "keep");
        sandbox.WriteFile("repo/output/other.txt", "other");
        WriteIndex(sandbox, "repo", "out/keep.txt");

        var tracked = await Protection.CheckAsync(await CaptureAsync(sandbox, "repo/out"));
        var untracked = await Protection.CheckAsync(await CaptureAsync(sandbox, "repo/output"));
        var root = await Protection.CheckAsync(await CaptureAsync(sandbox, "repo"));

        Assert.Equal(GitPathStatus.Tracked, tracked.Value);
        Assert.Equal(GitPathStatus.Untracked, untracked.Value);
        Assert.Equal(GitPathStatus.RepositoryRoot, root.Value);
    }

    [Fact]
    public async Task EnclosingRepositoryCanProtectAPathMissingFromTheNearestIndex()
    {
        using var sandbox = new TempSandbox();
        sandbox.WriteFile("outer/nested/bin/keep", "keep");
        WriteIndex(sandbox, "outer", "nested");
        WriteIndex(sandbox, "outer/nested");

        var tracked = await Protection.CheckAsync(await CaptureAsync(sandbox, "outer/nested/bin"));

        Assert.Equal(GitPathStatus.Tracked, tracked.Value);
    }

    [Fact]
    public async Task MissingIndexAndWorktreeGitFileAreUncertain()
    {
        using var sandbox = new TempSandbox();
        sandbox.CreateDirectory("missing/.git");
        sandbox.CreateDirectory("missing/bin");
        sandbox.WriteFile("worktree/.git", "gitdir: ../other/.git/worktrees/demo");
        sandbox.CreateDirectory("worktree/bin");

        var missing = await Protection.CheckAsync(await CaptureAsync(sandbox, "missing/bin"));
        var worktree = await Protection.CheckAsync(await CaptureAsync(sandbox, "worktree/bin"));

        Assert.Equal(ApplicationErrorCode.MissingPath, missing.Error?.Code);
        Assert.Equal(ApplicationErrorCode.SafetyBlocked, worktree.Error?.Code);
    }

    [Fact]
    public async Task AChecksumMismatchCannotReturnUntracked()
    {
        using var sandbox = new TempSandbox();
        sandbox.CreateDirectory("repo/bin");
        var path = WriteIndex(sandbox, "repo", "another.txt");
        var bytes = File.ReadAllBytes(path);
        bytes[^1] ^= 1;
        File.WriteAllBytes(path, bytes);

        var state = await Protection.CheckAsync(await CaptureAsync(sandbox, "repo/bin"));

        Assert.Equal(ApplicationErrorCode.StaleState, state.Error?.Code);
    }

    [Fact]
    public async Task NoRepositoryAndCancellationAreDistinct()
    {
        using var sandbox = new TempSandbox();
        sandbox.CreateDirectory("bin");
        var captured = await CaptureAsync(sandbox, "bin");
        Assert.Equal(GitPathStatus.OutsideRepository, (await Protection.CheckAsync(captured)).Value);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await Protection.CheckAsync(captured, cancellation.Token));
    }

    private static async Task<CleanupIdentitySnapshot> CaptureAsync(TempSandbox sandbox, string relative)
    {
        var allowed = CleanupPathBoundary.Create([sandbox.Root]).Value!.Validate(sandbox.Resolve(relative)).Value!;
        var snapshot = await new CleanupIdentityValidator(FileSystem).CaptureAsync(allowed);
        Assert.True(snapshot.IsSuccess, snapshot.Error?.Code.ToString());
        return snapshot.Value!;
    }

    private static string WriteIndex(TempSandbox sandbox, string repository, params string[] trackedPaths)
    {
        sandbox.CreateDirectory($"{repository}/.git");
        using var index = new MemoryStream();
        index.Write("DIRC"u8);
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32BigEndian(header, 2);
        BinaryPrimitives.WriteUInt32BigEndian(header[4..], (uint)trackedPaths.Length);
        index.Write(header);
        foreach (var path in trackedPaths)
        {
            var name = Encoding.UTF8.GetBytes(path);
            var entry = new byte[(62 + name.Length + 8) & ~7];
            BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(24), 0x81A4);
            BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(60), (ushort)name.Length);
            name.CopyTo(entry, 62);
            index.Write(entry);
        }
        index.Write(SHA1.HashData(index.ToArray()));
        var file = sandbox.Resolve($"{repository}/.git/index");
        File.WriteAllBytes(file, index.ToArray());
        return file;
    }
}
