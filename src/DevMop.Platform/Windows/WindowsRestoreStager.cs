using System.Runtime.InteropServices;
using System.Text;
using DevMop.Application.Contracts;
using DevMop.Application.Recovery;
using Microsoft.Win32.SafeHandles;

namespace DevMop.Platform.Windows;

/// <summary>Creates a same-directory partial and can commit it by handle without replacing another entry.</summary>
public sealed class WindowsRestoreStager : IRestoreStager
{
    private const uint ReadDirectoryAttributes = 0x0081;
    private const uint GenericWriteDeleteAttributes = 0x40010080;
    private const uint ShareReadWrite = 3;
    private const uint CreateNew = 1;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint Overlapped = 0x40000000;
    private const int FileRenameInfo = 3;
    private const int FileDispositionInfo = 4;

    public ValueTask<Outcome<IRestoreStage>> OpenAsync(RestoreTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return Result(ApplicationErrorCode.Unsupported);
        var handles = new Stack<SafeFileHandle>();
        SafeFileHandle? partial = null;
        bool created = false;
        bool transferred = false;
        try
        {
            foreach (var parent in target.Parents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var handle = WindowsApprovedEntryRemover.Open(parent.Path, ReadDirectoryAttributes, ShareReadWrite);
                handles.Push(handle);
                if (handle.IsInvalid) return Result(Map(Marshal.GetLastWin32Error()));
                var observed = WindowsFileSystemReader.ReadHandleEntry(handle, parent.Path, canonical: true);
                if (!observed.IsSuccess) return Result(observed.Error!.Code);
                var directory = observed.Value!;
                if (directory.IsReparsePoint || directory.Kind != FileSystemEntryKind.Directory ||
                    directory.Path != parent.Path || directory.Fingerprint?.Identity != parent.Identity)
                    return Result(ApplicationErrorCode.StaleState);
            }
            var directoryPath = Path.GetDirectoryName(target.Destination)!;
            if (target.Parents.IsDefaultOrEmpty || target.Parents[^1].Path != directoryPath)
                return Result(ApplicationErrorCode.SafetyBlocked);
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.Combine(directoryPath, $".devmop-{Guid.NewGuid():N}.partial");
            partial = CreateFileW(path, GenericWriteDeleteAttributes, 0, IntPtr.Zero, CreateNew,
                OpenReparsePoint | Overlapped, IntPtr.Zero);
            if (partial.IsInvalid) return Result(Map(Marshal.GetLastWin32Error()));
            created = true;
            var actual = WindowsFileSystemReader.ReadHandleEntry(partial, path, canonical: true);
            if (!actual.IsSuccess) return Result(actual.Error!.Code);
            if (actual.Value!.Path != path || actual.Value.IsReparsePoint || actual.Value.Kind != FileSystemEntryKind.File)
                return Result(ApplicationErrorCode.SafetyBlocked);
            var stream = new FileStream(partial, FileAccess.Write, 128 * 1024, isAsync: true);
            transferred = true;
            return ValueTask.FromResult(Outcome<IRestoreStage>.Success(new Stage(target.Destination, stream, handles)));
        }
        catch (IOException) { return Result(ApplicationErrorCode.IoFailure); }
        finally
        {
            if (!transferred)
            {
                if (created && partial is { IsInvalid: false }) DeleteOwnedPartial(partial);
                partial?.Dispose();
                while (handles.TryPop(out var handle)) handle.Dispose();
            }
        }
    }

    private sealed class Stage(string destination, FileStream stream, Stack<SafeFileHandle> handles) : IRestoreStage
    {
        private bool _committed;
        private bool _disposed;
        public Stream Content => stream;

        public ValueTask<Outcome<bool>> CommitAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || _committed)
                return ValueTask.FromResult(Outcome<bool>.Failure(ApplicationErrorCode.Conflict));
            try { stream.Flush(flushToDisk: true); }
            catch (IOException) { return ValueTask.FromResult(Outcome<bool>.Failure(ApplicationErrorCode.IoFailure)); }
            cancellationToken.ThrowIfCancellationRequested();
            var name = Encoding.Unicode.GetBytes(destination + '\0');
            int rootOffset = IntPtr.Size;
            int lengthOffset = rootOffset + IntPtr.Size;
            int nameOffset = lengthOffset + sizeof(int);
            var information = new byte[nameOffset + name.Length];
            BitConverter.GetBytes(name.Length - sizeof(char)).CopyTo(information, lengthOffset);
            name.CopyTo(information, nameOffset);
            if (!SetFileInformationByHandle(stream.SafeFileHandle, FileRenameInfo, information, (uint)information.Length))
                return ValueTask.FromResult(Outcome<bool>.Failure(Map(Marshal.GetLastWin32Error())));
            _committed = true;
            return ValueTask.FromResult(Outcome<bool>.Success(true));
        }

        public ValueTask DisposeAsync()
        {
            if (_disposed) return ValueTask.CompletedTask;
            _disposed = true;
            try
            {
                if (!_committed) DeleteOwnedPartial(stream.SafeFileHandle);
                stream.Dispose();
            }
            finally { while (handles.TryPop(out var handle)) handle.Dispose(); }
            return ValueTask.CompletedTask;
        }
    }

    private static void DeleteOwnedPartial(SafeFileHandle handle)
    {
        SetFileInformationByHandle(handle, FileDispositionInfo, [1], 1);
    }

    private static ValueTask<Outcome<IRestoreStage>> Result(ApplicationErrorCode error) =>
        ValueTask.FromResult(Outcome<IRestoreStage>.Failure(error));

    private static ApplicationErrorCode Map(int error) => error switch
    {
        80 or 183 => ApplicationErrorCode.Conflict,
        _ => WindowsApprovedEntryRemover.Map(error)
    };

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint shareMode, IntPtr securityAttributes,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int informationClass,
        byte[] information, uint size);
}
