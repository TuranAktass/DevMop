using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using DevMop.Application.Contracts;
using DevMop.Application.Discovery;

namespace DevMop.Application.Safety;

public interface IGitIndexReader
{
    ValueTask<Outcome<byte[]>> ReadGitIndexAsync(string path, CancellationToken cancellationToken);
}

public enum GitPathStatus { OutsideRepository, Untracked, Tracked, RepositoryRoot }

/// <summary>Checks the candidate and its descendants against every enclosing Git index.</summary>
public sealed class GitIndexProtection(ICleanupIdentityReader identities, IGitIndexReader indexes)
{
    public async ValueTask<Outcome<GitPathStatus>> CheckAsync(CleanupIdentitySnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        cancellationToken.ThrowIfCancellationRequested();
        var path = snapshot.Entry.Path;
        var directory = snapshot.Entry.Kind == FileSystemEntryKind.Directory ? path : Path.GetDirectoryName(path);
        var status = GitPathStatus.OutsideRepository;

        while (directory is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var markerPath = Path.Combine(directory, ".git");
            var marker = await identities.GetCanonicalEntryAsync(markerPath, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (marker.IsSuccess)
            {
                if (marker.Value!.IsReparsePoint || marker.Value.Kind != FileSystemEntryKind.Directory ||
                    !string.Equals(marker.Value.Path, markerPath, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Path.GetDirectoryName(marker.Value.Path), directory, StringComparison.Ordinal))
                    return Outcome<GitPathStatus>.Failure(ApplicationErrorCode.SafetyBlocked);
                if (directory == path) return Outcome<GitPathStatus>.Success(GitPathStatus.RepositoryRoot);

                var indexPath = Path.Combine(marker.Value.Path, "index");
                var index = await indexes.ReadGitIndexAsync(indexPath, cancellationToken);
                if (!index.IsSuccess) return Outcome<GitPathStatus>.Failure(index.Error!.Code);
                var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
                var inspected = InspectIndex(index.Value!, relative, cancellationToken);
                if (!inspected.IsSuccess) return Outcome<GitPathStatus>.Failure(inspected.Error!.Code);
                if (inspected.Value) return Outcome<GitPathStatus>.Success(GitPathStatus.Tracked);
                status = GitPathStatus.Untracked;
            }
            else if (marker.Error!.Code != ApplicationErrorCode.MissingPath)
            {
                return Outcome<GitPathStatus>.Failure(marker.Error.Code);
            }

            directory = Path.GetDirectoryName(directory);
        }

        return Outcome<GitPathStatus>.Success(status);
    }

    private static Outcome<bool> InspectIndex(ReadOnlySpan<byte> file, string relative, CancellationToken cancellationToken)
    {
        const int HeaderLength = 12;
        const int HashLength = 20;
        const int EntryHeaderLength = 62;
        var utf8 = new UTF8Encoding(false, true);
        cancellationToken.ThrowIfCancellationRequested();
        if (file.Length < HeaderLength + HashLength || !file[..4].SequenceEqual("DIRC"u8))
            return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
        var version = BinaryPrimitives.ReadUInt32BigEndian(file[4..]);
        if (version is not (2 or 3)) return Outcome<bool>.Failure(ApplicationErrorCode.Unsupported);
        var data = file[..^HashLength];
        // SHA-1 here checks the checksum defined by the Git index format.
        if (!SHA1.HashData(data).AsSpan().SequenceEqual(file[^HashLength..]))
            return Outcome<bool>.Failure(ApplicationErrorCode.StaleState);
        var count = BinaryPrimitives.ReadUInt32BigEndian(data[8..]);
        if (count > (data.Length - HeaderLength) / 64)
            return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);

        int offset = HeaderLength;
        bool tracked = false;
        for (uint entry = 0; entry < count; entry++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (data.Length - offset < EntryHeaderLength) return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
            var mode = BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 24)..]) & 0xF000;
            if (mode is not (0x8000 or 0xA000 or 0xE000))
                return Outcome<bool>.Failure(ApplicationErrorCode.Unsupported);

            var flags = BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 60)..]);
            bool extended = (flags & 0x4000) != 0;
            if (extended && version == 2) return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
            int nameStart = offset + EntryHeaderLength + (extended ? 2 : 0);
            if (nameStart >= data.Length) return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
            int nameLength = data[nameStart..].IndexOf((byte)0);
            if (nameLength <= 0 || (flags & 0xFFF) != Math.Min(nameLength, 0xFFF))
                return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
            int end = nameStart + nameLength;
            int next = offset + ((end - offset + 8) & ~7);
            if (next > data.Length || data[end..next].ContainsAnyExcept((byte)0))
                return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);

            string name;
            try { name = utf8.GetString(data[nameStart..end]); }
            catch (DecoderFallbackException) { return Outcome<bool>.Failure(ApplicationErrorCode.Unsupported); }
            if (name.Contains('\\') || !ProjectPathResolver.TryNormalizeRelativePath(name, out _))
                return Outcome<bool>.Failure(ApplicationErrorCode.SafetyBlocked);
            tracked |= RelativeContains(relative, name) || RelativeContains(name, relative);
            offset = next;
        }

        while (offset < data.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (data.Length - offset < 8) return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
            if (data[offset] is < (byte)'A' or > (byte)'Z')
                return Outcome<bool>.Failure(ApplicationErrorCode.Unsupported);
            var size = BinaryPrimitives.ReadUInt32BigEndian(data[(offset + 4)..]);
            if (size > data.Length - offset - 8) return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
            offset += checked((int)size + 8);
        }

        return Outcome<bool>.Success(tracked);
    }

    private static bool RelativeContains(string path, string parent) =>
        path.Equals(parent, StringComparison.OrdinalIgnoreCase) ||
        (path.Length > parent.Length && path[parent.Length] == '/' && path.StartsWith(parent, StringComparison.OrdinalIgnoreCase));
}
