namespace DevMop.Testing;

/// <summary>Owns one isolated directory beneath the operating system temp directory.</summary>
public sealed class TempSandbox : IDisposable
{
    private readonly string _boundary;
    private bool _disposed;

    public string Root { get; }

    public TempSandbox()
    {
        Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "DevMop.Tests", Guid.NewGuid().ToString("N")));
        _boundary = Root + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(Root);
    }

    public string Resolve(string relativePath)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
            throw new ArgumentException("A relative fixture path is required.", nameof(relativePath));
        var fullPath = Path.GetFullPath(Path.Combine(Root, relativePath));
        if (!fullPath.StartsWith(_boundary, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Fixture path escapes the sandbox.", nameof(relativePath));
        return fullPath;
    }

    public string CreateDirectory(string relativePath)
    {
        var fullPath = Resolve(relativePath);
        EnsureDirectories(fullPath);
        return fullPath;
    }

    public string WriteFile(string relativePath, string contents = "")
    {
        var fullPath = Resolve(relativePath);
        var parent = Path.GetDirectoryName(fullPath)!;
        if (!StringComparer.OrdinalIgnoreCase.Equals(parent, Root)) EnsureDirectories(parent);
        if (File.Exists(fullPath) || Directory.Exists(fullPath))
            throw new IOException("Fixture entry already exists.");
        using var stream = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var writer = new StreamWriter(stream);
        writer.Write(contents);
        return fullPath;
    }

    private void EnsureDirectories(string fullPath)
    {
        var relative = Path.GetRelativePath(Root, fullPath);
        var current = Root;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (segment.Length == 0 || segment == ".") continue;
            current = Path.Combine(current, segment);
            if (File.Exists(current) || Directory.Exists(current))
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Fixture path crosses a reparse point.");
                if (!Directory.Exists(current)) throw new IOException("Fixture path crosses a file.");
            }
            else Directory.CreateDirectory(current);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (!Directory.Exists(Root)) return;
        if ((File.GetAttributes(Root) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Sandbox root was replaced by a reparse point; refusing cleanup.");
        RemoveContents(Root);
        Directory.Delete(Root, recursive: false);
    }

    private static void RemoveContents(string directory)
    {
        foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
        {
            var attributes = File.GetAttributes(entry);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                if ((attributes & FileAttributes.Directory) != 0)
                    Directory.Delete(entry, recursive: false);
                else File.Delete(entry);
            }
            else if ((attributes & FileAttributes.Directory) != 0)
            {
                RemoveContents(entry);
                Directory.Delete(entry, recursive: false);
            }
            else File.Delete(entry);
        }
    }
}
