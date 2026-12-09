using System.Buffers;
using System.Security.Cryptography;
using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Application.Recovery;

public interface IVerifiedFileReader
{
    ValueTask<Outcome<Stream>> OpenAsync(CleanupIdentitySnapshot snapshot, CancellationToken cancellationToken);
}

public sealed class VerifiedModel
{
    public RecoveryArtifact Artifact { get; }
    public CleanupIdentitySnapshot Observation { get; }

    internal VerifiedModel(RecoveryArtifact artifact, CleanupIdentitySnapshot observation)
    {
        Artifact = artifact;
        Observation = observation;
    }
}

public sealed class ModelVerifier(IModelRepositoryClient repository, CleanupIdentityValidator identities, IVerifiedFileReader files)
{
    public async ValueTask<Outcome<VerifiedModel>> VerifyAsync(string projectRoot, ModelSourceReference source,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var supplied = ModelSourceDiscovery.Validate(source);
        if (!supplied.IsSuccess) return Outcome<VerifiedModel>.Failure(supplied.Error!.Code);
        var reference = supplied.Value!;
        var boundary = CleanupPathBoundary.Create([projectRoot], cancellationToken);
        if (!boundary.IsSuccess) return Outcome<VerifiedModel>.Failure(boundary.Error!.Code);
        var path = Path.Combine(projectRoot, reference.RelativeDestination.Replace('/', Path.DirectorySeparatorChar));
        var scoped = boundary.Value!.Validate(path, cancellationToken);
        if (!scoped.IsSuccess) return Outcome<VerifiedModel>.Failure(scoped.Error!.Code);
        var capture = await identities.CaptureAsync(scoped.Value!, cancellationToken);
        if (!capture.IsSuccess) return Outcome<VerifiedModel>.Failure(capture.Error!.Code);
        var snapshot = capture.Value!;
        if (snapshot.Entry.Kind != FileSystemEntryKind.File)
            return Outcome<VerifiedModel>.Failure(ApplicationErrorCode.InvalidInput);

        var resolved = await repository.ResolveAsync(reference, cancellationToken);
        if (!resolved.IsSuccess) return Outcome<VerifiedModel>.Failure(resolved.Error!.Code);
        var remote = resolved.Value!;
        if (remote.Repository != reference.Repository || remote.RemoteFileName != reference.RemoteFileName ||
            !RecoveryPath.IsCommit(remote.Revision) || (RecoveryPath.IsCommit(reference.Revision) &&
                !remote.Revision.Equals(reference.Revision, StringComparison.OrdinalIgnoreCase)))
            return Outcome<VerifiedModel>.Failure(ApplicationErrorCode.StaleState);
        if (remote.SizeBytes is not >= 0 || remote.Sha256 is not { Length: 64 } sha || !sha.All(Uri.IsHexDigit))
            return Outcome<VerifiedModel>.Failure(ApplicationErrorCode.Unavailable);
        if (snapshot.Entry.Size.LogicalBytes != remote.SizeBytes.Value)
            return Outcome<VerifiedModel>.Failure(ApplicationErrorCode.StaleState);

        var opened = await files.OpenAsync(snapshot, cancellationToken);
        if (!opened.IsSuccess) return Outcome<VerifiedModel>.Failure(opened.Error!.Code);
        using var stream = opened.Value!;
        var result = await RecoveryHash.MeasureAsync(stream, remote.SizeBytes.Value, cancellationToken);
        if (!result.IsSuccess) return Outcome<VerifiedModel>.Failure(result.Error!.Code);
        if (!RecoveryHash.Equal(result.Value!, sha)) return Outcome<VerifiedModel>.Failure(ApplicationErrorCode.StaleState);
        var checkedIdentity = await identities.RevalidateAsync(snapshot, cancellationToken);
        if (!checkedIdentity.IsSuccess) return Outcome<VerifiedModel>.Failure(checkedIdentity.Error!.Code);

        return Outcome<VerifiedModel>.Success(new VerifiedModel(new RecoveryArtifact(reference.RelativeDestination,
            remote.Repository, remote.Revision, remote.RemoteFileName, sha.ToLowerInvariant(), remote.SizeBytes.Value,
            RecoveryVerificationStatus.ContentVerified, RecoveryRecipeKind.DownloadVerifiedSource), snapshot));
    }
}

public static class RecoveryHash
{
    public static ValueTask<Outcome<byte[]>> MeasureAsync(Stream source, long expectedSize,
        CancellationToken cancellationToken = default) => CopyAsync(source, Stream.Null, expectedSize, cancellationToken);

    public static async ValueTask<Outcome<byte[]>> CopyAsync(Stream source, Stream destination, long expectedSize,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (expectedSize < 0) return Outcome<byte[]>.Failure(ApplicationErrorCode.InvalidInput);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
        try
        {
            long remaining = expectedSize;
            while (remaining > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var read = await source.ReadAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), cancellationToken);
                if (read == 0) return Outcome<byte[]>.Failure(ApplicationErrorCode.StaleState);
                hash.AppendData(buffer.AsSpan(0, read));
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                remaining -= read;
            }
            if (await source.ReadAsync(buffer.AsMemory(0, 1), cancellationToken) != 0)
                return Outcome<byte[]>.Failure(ApplicationErrorCode.StaleState);
            cancellationToken.ThrowIfCancellationRequested();
            return Outcome<byte[]>.Success(hash.GetHashAndReset());
        }
        catch (IOException)
        {
            return Outcome<byte[]>.Failure(ApplicationErrorCode.IoFailure);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    public static bool Equal(byte[] measured, string expectedHex) =>
        expectedHex.Length == 64 && expectedHex.All(Uri.IsHexDigit) &&
        CryptographicOperations.FixedTimeEquals(measured, Convert.FromHexString(expectedHex));
}
