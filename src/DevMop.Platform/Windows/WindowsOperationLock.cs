using System.Runtime.InteropServices;
using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using Microsoft.Win32.SafeHandles;

namespace DevMop.Platform.Windows;

/// <summary>Holds an exclusive kernel file handle for the duration of a mutation operation.</summary>
public sealed class WindowsOperationLock(string directory) : IMutationLock
{
    private const string LockName = "operation.lock";
    private const uint GenericReadWrite = 0xC0000000;
    private const uint OpenAlways = 4;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const int FileAttributeTagInfo = 9;

    public async ValueTask<Outcome<IAsyncDisposable>> AcquireAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var boundary = CleanupPathBoundary.Create([directory], cancellationToken);
        if (!boundary.IsSuccess) return Outcome<IAsyncDisposable>.Failure(boundary.Error!.Code);
        var authorization = boundary.Value!.Validate(Path.Combine(directory, LockName), cancellationToken);
        if (!authorization.IsSuccess) return Outcome<IAsyncDisposable>.Failure(authorization.Error!.Code);

        var allowed = authorization.Value!;
        var reader = new WindowsFileSystemReader();
        string current = Path.GetPathRoot(allowed.Root)!;
        var components = allowed.Root[current.Length..].Split(Path.DirectorySeparatorChar);
        string? canonicalParent = null;
        for (int index = 0; index <= components.Length; index++)
        {
            var result = await reader.GetCanonicalEntryAsync(current, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!result.IsSuccess) return Outcome<IAsyncDisposable>.Failure(result.Error!.Code);
            var entry = result.Value!;
            if (entry.Kind != FileSystemEntryKind.Directory || entry.IsReparsePoint ||
                !string.Equals(entry.Path, current, StringComparison.OrdinalIgnoreCase) ||
                (canonicalParent is not null && Path.GetDirectoryName(entry.Path) != canonicalParent))
                return Outcome<IAsyncDisposable>.Failure(ApplicationErrorCode.SafetyBlocked);
            canonicalParent = entry.Path;
            if (index < components.Length) current = Path.Combine(current, components[index]);
        }

        var expected = Path.Combine(canonicalParent!, LockName);
        var handle = CreateFileW(expected, GenericReadWrite, 0, IntPtr.Zero, OpenAlways,
            OpenReparsePoint | BackupSemantics, IntPtr.Zero);
        bool acquired = false;
        try
        {
            if (handle.IsInvalid) return Outcome<IAsyncDisposable>.Failure(MapError(Marshal.GetLastWin32Error()));
            cancellationToken.ThrowIfCancellationRequested();
            if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfo, out var attributes, 8))
                return Outcome<IAsyncDisposable>.Failure(MapError(Marshal.GetLastWin32Error()));
            if (((FileAttributes)attributes.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return Outcome<IAsyncDisposable>.Failure(ApplicationErrorCode.SafetyBlocked);
            var resolved = WindowsFileSystemReader.ReadCanonicalPath(handle);
            if (!resolved.IsSuccess) return Outcome<IAsyncDisposable>.Failure(resolved.Error!.Code);
            if (!string.Equals(resolved.Value, expected, StringComparison.Ordinal))
                return Outcome<IAsyncDisposable>.Failure(ApplicationErrorCode.SafetyBlocked);
            acquired = true;
            return Outcome<IAsyncDisposable>.Success(new Lease(handle));
        }
        finally
        {
            if (!acquired) handle.Dispose();
        }
    }

    private static ApplicationErrorCode MapError(int error) => error switch
    {
        2 or 3 => ApplicationErrorCode.MissingPath,
        5 => ApplicationErrorCode.AccessDenied,
        32 or 33 => ApplicationErrorCode.Conflict,
        _ => ApplicationErrorCode.IoFailure
    };

    private sealed class Lease(SafeFileHandle handle) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            handle.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag
    {
        public uint Attributes;
        public uint ReparseTag;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint shareMode, IntPtr securityAttributes,
        uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass,
        out AttributeTag tag, uint size);
}
