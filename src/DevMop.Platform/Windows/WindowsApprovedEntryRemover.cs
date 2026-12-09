using System.Runtime.InteropServices;
using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using Microsoft.Win32.SafeHandles;

namespace DevMop.Platform.Windows;

/// <summary>Rechecks identity on held handles and removes exactly one file or empty directory.</summary>
public sealed class WindowsApprovedEntryRemover : IApprovedEntryRemover
{
    private const uint FileListDirectory = 0x0001;
    private const uint FileReadAttributes = 0x0080;
    private const uint Delete = 0x00010000;
    private const uint ShareRead = 1;
    private const uint ShareReadWrite = 3;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const int FileDispositionInfo = 4;

    public async ValueTask<Outcome<bool>> RemoveAsync(ApprovedEntryRemoval removal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(removal);
        cancellationToken.ThrowIfCancellationRequested();
        if (removal.Action != CleanupAction.PermanentlyDelete)
            return Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput);
        if (!OperatingSystem.IsWindows()) return Outcome<bool>.Failure(ApplicationErrorCode.Unsupported);
        var expected = removal.Observation.Entry;
        var handles = new Stack<SafeFileHandle>();
        try
        {
            foreach (var ancestor in removal.Observation.Ancestors)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var handle = Open(ancestor.Path, FileListDirectory | FileReadAttributes, ShareReadWrite);
                handles.Push(handle);
                if (handle.IsInvalid) return Outcome<bool>.Failure(Map(Marshal.GetLastWin32Error()));
                var read = WindowsFileSystemReader.ReadHandleEntry(handle, ancestor.Path, canonical: true);
                if (!read.IsSuccess) return Outcome<bool>.Failure(read.Error!.Code);
                var entry = read.Value!;
                if (entry.Path != ancestor.Path || entry.IsReparsePoint || entry.Kind != FileSystemEntryKind.Directory ||
                    entry.Fingerprint?.Identity != ancestor.Identity)
                    return Outcome<bool>.Failure(ApplicationErrorCode.StaleState);
            }

            using (var target = Open(expected.Path, Delete | FileReadAttributes, ShareRead))
            {
                if (target.IsInvalid) return Outcome<bool>.Failure(Map(Marshal.GetLastWin32Error()));
                var read = WindowsFileSystemReader.ReadHandleEntry(target, expected.Path, canonical: true);
                if (!read.IsSuccess) return Outcome<bool>.Failure(read.Error!.Code);
                var observed = read.Value!;
                if (observed.IsReparsePoint || observed.Kind != expected.Kind || observed.Path != expected.Path ||
                    observed.Fingerprint != expected.Fingerprint)
                    return Outcome<bool>.Failure(ApplicationErrorCode.StaleState);
                cancellationToken.ThrowIfCancellationRequested();
                if (DateTimeOffset.UtcNow >= removal.ExpiresUtc)
                    return Outcome<bool>.Failure(ApplicationErrorCode.StaleState);
                byte deleteFile = 1;
                if (!SetFileInformationByHandle(target, FileDispositionInfo, ref deleteFile, 1))
                    return Outcome<bool>.Failure(Map(Marshal.GetLastWin32Error()));
            }

            // Once deletion has been requested, an unresolved observation must be journaled even if cancelled.
            var after = await new WindowsFileSystemReader().GetCanonicalEntryAsync(expected.Path, CancellationToken.None);
            return Outcome<bool>.Success(after.Error?.Code == ApplicationErrorCode.MissingPath);
        }
        finally
        {
            while (handles.TryPop(out var handle)) handle.Dispose();
        }
    }

    internal static SafeFileHandle Open(string path, uint access, uint share) => CreateFileW(path, access, share,
        IntPtr.Zero, OpenExisting, OpenReparsePoint | BackupSemantics, IntPtr.Zero);

    internal static ApplicationErrorCode Map(int error) => error switch
    {
        2 or 3 => ApplicationErrorCode.MissingPath,
        5 or 32 or 33 => ApplicationErrorCode.AccessDenied,
        145 => ApplicationErrorCode.Conflict,
        _ => ApplicationErrorCode.IoFailure
    };

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint shareMode, IntPtr securityAttributes,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass,
        ref byte information, uint size);
}
