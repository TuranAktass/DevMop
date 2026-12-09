using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Domain;

namespace DevMop.Application.Recovery;

public sealed class DurableRecoveryManifest
{
    public RecoveryManifest Manifest { get; }

    internal DurableRecoveryManifest(RecoveryManifest manifest) => Manifest = manifest;
}

public sealed class DurableRecoveryStore(IRecoveryManifestRepository repository, ICleanupIdentityReader identities,
    string stateDirectory)
{
    public async ValueTask<Outcome<DurableRecoveryManifest>> SaveAsync(RecoveryManifest manifest,
        IEnumerable<string> cleanupRoots, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(cleanupRoots);
        var normalized = RecoveryManifestCodec.Validate(manifest, cancellationToken);
        if (!normalized.IsSuccess) return Outcome<DurableRecoveryManifest>.Failure(normalized.Error!.Code);
        var location = await ValidateLocationAsync(identities, stateDirectory, cleanupRoots, cancellationToken);
        if (!location.IsSuccess) return Outcome<DurableRecoveryManifest>.Failure(location.Error!.Code);

        var saved = await repository.SaveDurablyAsync(normalized.Value!, cancellationToken);
        if (!saved.IsSuccess) return Outcome<DurableRecoveryManifest>.Failure(saved.Error!.Code);
        var loaded = await repository.GetAsync(manifest.Id, cancellationToken);
        if (!loaded.IsSuccess) return Outcome<DurableRecoveryManifest>.Failure(loaded.Error!.Code);
        var expected = RecoveryManifestCodec.Encode(normalized.Value!, cancellationToken);
        var actual = RecoveryManifestCodec.Encode(loaded.Value!, cancellationToken);
        return expected.IsSuccess && actual.IsSuccess && expected.Value!.AsSpan().SequenceEqual(actual.Value!)
            ? Outcome<DurableRecoveryManifest>.Success(new DurableRecoveryManifest(normalized.Value!))
            : Outcome<DurableRecoveryManifest>.Failure(ApplicationErrorCode.StaleState);
    }

    public static async ValueTask<Outcome<bool>> ValidateLocationAsync(ICleanupIdentityReader identities,
        string stateDirectory, IEnumerable<string> cleanupRoots, CancellationToken cancellationToken = default)
    {
        if (!CleanupPathBoundary.TryCanonicalize(stateDirectory, out var state))
            return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
        var stateEntry = await identities.GetCanonicalEntryAsync(state, cancellationToken);
        if (!stateEntry.IsSuccess) return Outcome<bool>.Failure(stateEntry.Error!.Code);
        if (stateEntry.Value!.IsReparsePoint || stateEntry.Value.Kind != FileSystemEntryKind.Directory ||
            !string.Equals(state, stateEntry.Value.Path, StringComparison.OrdinalIgnoreCase))
            return Outcome<bool>.Failure(ApplicationErrorCode.SafetyBlocked);
        var hasRoot = false;
        foreach (var root in cleanupRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hasRoot = true;
            if (!CleanupPathBoundary.TryCanonicalize(root, out var cleanupRoot) || Contains(state, cleanupRoot))
                return Outcome<bool>.Failure(ApplicationErrorCode.SafetyBlocked);
            var entry = await identities.GetCanonicalEntryAsync(cleanupRoot, cancellationToken);
            if (!entry.IsSuccess) return Outcome<bool>.Failure(entry.Error!.Code);
            if (entry.Value!.IsReparsePoint || entry.Value.Kind != FileSystemEntryKind.Directory ||
                !string.Equals(cleanupRoot, entry.Value.Path, StringComparison.OrdinalIgnoreCase) ||
                Contains(stateEntry.Value.Path, entry.Value.Path))
                return Outcome<bool>.Failure(ApplicationErrorCode.SafetyBlocked);
        }
        return hasRoot ? Outcome<bool>.Success(true) : Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
    }

    private static bool Contains(string path, string parent) => path.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
