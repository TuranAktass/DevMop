using System.Diagnostics;
using System.Runtime.CompilerServices;
using DevMop.Application.Contracts;

namespace DevMop.Application.Discovery;

internal sealed class MeasuredFileSystem(IReadOnlyFileSystem inner) : IReadOnlyFileSystem
{
    internal long MetadataCalls { get; private set; }
    internal long DirectoryEnumerations { get; private set; }
    internal double MetadataMilliseconds => Stopwatch.GetElapsedTime(0, _metadataTicks).TotalMilliseconds;
    internal double EnumerationMilliseconds => Stopwatch.GetElapsedTime(0, _enumerationTicks).TotalMilliseconds;
    private long _metadataTicks;
    private long _enumerationTicks;

    public async ValueTask<Outcome<FileSystemEntry>> GetEntryAsync(string path, CancellationToken cancellationToken)
    {
        MetadataCalls++;
        var start = Stopwatch.GetTimestamp();
        try { return await inner.GetEntryAsync(path, cancellationToken); }
        finally { _metadataTicks += Stopwatch.GetTimestamp() - start; }
    }

    public async ValueTask<Outcome<string>> ReadTextAsync(string path, int maxBytes, CancellationToken cancellationToken)
    {
        MetadataCalls++;
        var start = Stopwatch.GetTimestamp();
        try { return await inner.ReadTextAsync(path, maxBytes, cancellationToken); }
        finally { _metadataTicks += Stopwatch.GetTimestamp() - start; }
    }

    public async IAsyncEnumerable<Outcome<FileSystemEntry>> EnumerateChildrenAsync(string directoryPath,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        DirectoryEnumerations++;
        await using var iterator = inner.EnumerateChildrenAsync(directoryPath, cancellationToken).GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            var start = Stopwatch.GetTimestamp();
            bool next;
            try { next = await iterator.MoveNextAsync(); }
            finally { _enumerationTicks += Stopwatch.GetTimestamp() - start; }
            if (!next) yield break;
            yield return iterator.Current;
        }
    }
}
