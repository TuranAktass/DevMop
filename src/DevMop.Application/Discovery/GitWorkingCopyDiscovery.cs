using DevMop.Application.Contracts;

namespace DevMop.Application.Discovery;

internal sealed class GitWorkingCopyDiscovery(IReadOnlyFileSystem files, ScanScope scope)
{
    private const int MaximumGitText = 4096;

    internal async ValueTask<GitWorkingCopy> InspectAsync(FileSystemEntry marker, string workingCopy, CancellationToken token)
    {
        if (marker.Kind == FileSystemEntryKind.Directory)
        {
            var head = await ReadAsync(Path.Combine(marker.Path, "HEAD"), token);
            return ValidHead(head) && await HasGitObjectsAsync(marker.Path, token)
                ? new(marker.Path, workingCopy, false, "Git repository metadata", false)
                : Unverified("Git directory metadata is incomplete");
        }

        var pointer = await ReadAsync(marker.Path, token);
        if (pointer is null || !pointer.StartsWith("gitdir: ", StringComparison.Ordinal) ||
            !TryResolve(pointer[8..], workingCopy, out var privateDirectory) || !IsAuthorized(privateDirectory))
            return Unverified("Git pointer is invalid or outside observed scan roots");

        if (!ValidHead(await ReadAsync(Path.Combine(privateDirectory, "HEAD"), token)))
            return Unverified("Git administrative HEAD is unavailable");

        var commonText = await ReadAsync(Path.Combine(privateDirectory, "commondir"), token);
        if (commonText is null)
            return await HasGitObjectsAsync(privateDirectory, token)
                ? new(null, workingCopy, false, "Git administrative pointer", false)
                : Unverified("Standalone Git administrative metadata is incomplete");

        if (!TryResolve(commonText, privateDirectory, out var common) || !IsAuthorized(common) ||
            !string.Equals(Path.GetDirectoryName(privateDirectory), Path.Combine(common, "worktrees"), StringComparison.OrdinalIgnoreCase))
            return Unverified("Git common directory is outside scope or has an unexpected layout");

        var reversePointer = await ReadAsync(Path.Combine(privateDirectory, "gitdir"), token);
        if (!TryResolve(reversePointer, privateDirectory, out var reverse) ||
            !string.Equals(reverse, marker.Path, StringComparison.OrdinalIgnoreCase) ||
            !ValidHead(await ReadAsync(Path.Combine(common, "HEAD"), token)) || !await HasGitObjectsAsync(common, token))
            return Unverified("Git worktree backlink or common directory metadata is invalid");

        // A bare common directory has no primary working copy. Its own path remains a stable identity key.
        var primary = Path.GetFileName(common).Equals(".git", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(common) : null;
        return new(common, primary, true, "Git commondir and verified worktree backlink", false);
    }

    private async ValueTask<bool> HasGitObjectsAsync(string directory, CancellationToken token)
    {
        var objects = Path.Combine(directory, "objects");
        var refs = Path.Combine(directory, "refs");
        return IsAuthorized(objects) && IsAuthorized(refs) &&
            await ScanRootResolver.ValidateDirectoryPathAsync(files, objects, token) is null &&
            await ScanRootResolver.ValidateDirectoryPathAsync(files, refs, token) is null;
    }

    private async ValueTask<string?> ReadAsync(string path, CancellationToken token)
    {
        if (!IsAuthorized(path) || await ScanRootResolver.ValidateDirectoryPathAsync(files,
                Path.GetDirectoryName(path)!, token) is not null)
            return null;
        var result = await files.ReadTextAsync(path, MaximumGitText, token);
        if (!result.IsSuccess) return null;
        var text = result.Value!.TrimEnd('\r', '\n');
        return text.Length > 0 && !text.Any(char.IsControl) ? text : null;
    }

    private bool IsAuthorized(string path) => scope.Roots.Any(root => ScanScope.IsSameOrDescendant(path, root.Path)) &&
        !scope.IsExcludedCanonical(path);

    private static bool ValidHead(string? head) => head is not null &&
        (head.StartsWith("ref: refs/", StringComparison.Ordinal) && head.Length > 10 ||
         head.Length is 40 or 64 && head.All(Uri.IsHexDigit));

    private static bool TryResolve(string? path, string directory, out string fullPath)
    {
        fullPath = "";
        if (string.IsNullOrWhiteSpace(path) || path != path.Trim() || path.IndexOfAny(['~', '*', '?', '"', '<', '>', '|']) >= 0 ||
            (Path.IsPathRooted(path) && !Path.IsPathFullyQualified(path))) return false;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path, directory));
            if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
                return false;
            return !fullPath[Path.GetPathRoot(fullPath)!.Length..].Contains(':');
        }
        catch (Exception exception) when (exception is ArgumentException or IOException) { return false; }
    }

    private static GitWorkingCopy Unverified(string evidence) => new(null, null, false, evidence, true);
}
