using System.Runtime.InteropServices;
using DevMop.Application.Contracts;
using DevMop.Application.Recovery;
using DevMop.Application.Safety;

namespace DevMop.Platform.Windows;

public sealed class WindowsVerifiedFileReader : IVerifiedFileReader
{
    public ValueTask<Outcome<Stream>> OpenAsync(CleanupIdentitySnapshot snapshot, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
            return ValueTask.FromResult(Outcome<Stream>.Failure(ApplicationErrorCode.Unsupported));
        var expected = snapshot.Entry;
        if (expected.Kind != FileSystemEntryKind.File)
            return ValueTask.FromResult(Outcome<Stream>.Failure(ApplicationErrorCode.InvalidInput));
        var handle = WindowsApprovedEntryRemover.Open(expected.Path, 0x0081, 1);
        bool transferred = false;
        try
        {
            if (handle.IsInvalid)
                return ValueTask.FromResult(Outcome<Stream>.Failure(WindowsApprovedEntryRemover.Map(Marshal.GetLastWin32Error())));
            var observed = WindowsFileSystemReader.ReadHandleEntry(handle, expected.Path, canonical: true);
            if (!observed.IsSuccess) return ValueTask.FromResult(Outcome<Stream>.Failure(observed.Error!.Code));
            var current = observed.Value!;
            if (current.Path != expected.Path || current.IsReparsePoint || current.Kind != expected.Kind ||
                current.Fingerprint != expected.Fingerprint)
                return ValueTask.FromResult(Outcome<Stream>.Failure(ApplicationErrorCode.StaleState));
            var stream = new FileStream(handle, FileAccess.Read, 128 * 1024, isAsync: false);
            transferred = true;
            return ValueTask.FromResult(Outcome<Stream>.Success(stream));
        }
        catch (IOException) { return ValueTask.FromResult(Outcome<Stream>.Failure(ApplicationErrorCode.IoFailure)); }
        finally { if (!transferred) handle.Dispose(); }
    }
}
