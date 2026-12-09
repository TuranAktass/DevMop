using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using DevMop.Application.Cleanup;
using DevMop.Application.Contracts;
using Microsoft.Win32.SafeHandles;

namespace DevMop.Platform.Windows;

/// <summary>Requests the Windows recycle operation for a single approved regular file.</summary>
public sealed class WindowsRecycleBinRemover : IApprovedEntryRemover
{
    private const uint ReadAttributes = 0x0080;
    private const uint ReadData = 1;
    private const uint ShareReadWrite = 3;
    private const uint ShareReadDelete = 5;
    private const uint FileSystemPath = 0x80058000;
    private static readonly Guid ShellItemId = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private static readonly Guid TransferHandler = new("D5E346A1-F753-4932-B403-4574800E2498");
    private static readonly Guid TransferId = new("00ADB003-BDE9-45C6-8E29-D09F9353E108");
    private static readonly Guid RecycleBinFolder = new("B7534046-3ECB-4C18-BE4E-64CD4CB7D6AC");

    public ValueTask<Outcome<bool>> RemoveAsync(ApprovedEntryRemoval removal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(removal);
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows() || removal.Observation.Entry.Kind != FileSystemEntryKind.File)
            return ValueTask.FromResult(Outcome<bool>.Failure(ApplicationErrorCode.Unsupported));
        if (removal.Action != CleanupAction.Recycle)
            return ValueTask.FromResult(Outcome<bool>.Failure(ApplicationErrorCode.InvalidInput));

        var completion = new TaskCompletionSource<Outcome<bool>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                completion.SetResult(OperatingSystem.IsWindows() ? Recycle(removal, cancellationToken)
                    : Outcome<bool>.Failure(ApplicationErrorCode.Unsupported));
            }
            catch (OperationCanceledException) { completion.SetCanceled(cancellationToken); }
            catch (Exception error) { completion.SetException(error); }
        }) { IsBackground = true };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return new ValueTask<Outcome<bool>>(completion.Task);
    }

    [SupportedOSPlatform("windows")]
    private static Outcome<bool> Recycle(ApprovedEntryRemoval removal, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var initialized = CoInitializeEx(IntPtr.Zero, 2);
        if (initialized < 0) return Outcome<bool>.Failure(ApplicationErrorCode.Unsupported);
        var expected = removal.Observation.Entry;
        var handles = new Stack<SafeFileHandle>();
        IShellItem? source = null, parent = null, bin = null, recycled = null;
        ITransferSource? transfer = null;
        try
        {
            foreach (var ancestor in removal.Observation.Ancestors)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var handle = WindowsApprovedEntryRemover.Open(ancestor.Path, ReadData | ReadAttributes, ShareReadWrite);
                handles.Push(handle);
                if (handle.IsInvalid)
                    return Outcome<bool>.Failure(WindowsApprovedEntryRemover.Map(Marshal.GetLastWin32Error()));
                var ancestorEntry = WindowsFileSystemReader.ReadHandleEntry(handle, ancestor.Path, canonical: true);
                if (!ancestorEntry.IsSuccess) return Outcome<bool>.Failure(ancestorEntry.Error!.Code);
                if (ancestorEntry.Value!.IsReparsePoint || ancestorEntry.Value.Kind != FileSystemEntryKind.Directory ||
                    ancestorEntry.Value.Fingerprint?.Identity != ancestor.Identity || ancestorEntry.Value.Path != ancestor.Path)
                    return Outcome<bool>.Failure(ApplicationErrorCode.StaleState);
            }

            int result;
            bool movedIntoBin;
            using (var file = WindowsApprovedEntryRemover.Open(expected.Path, ReadData | ReadAttributes, ShareReadDelete))
            {
                if (file.IsInvalid)
                    return Outcome<bool>.Failure(WindowsApprovedEntryRemover.Map(Marshal.GetLastWin32Error()));
                if (SHCreateItemFromParsingName(expected.Path, IntPtr.Zero, ShellItemId, out source) != 0 ||
                    source is null || !IsSameShellPath(source, expected.Path) || source.GetParent(out parent) != 0 ||
                    parent is null || parent.BindToHandler(IntPtr.Zero, TransferHandler, TransferId, out transfer) != 0 ||
                    transfer is null || SHGetKnownFolderItem(RecycleBinFolder, 0, IntPtr.Zero, ShellItemId, out bin) != 0 ||
                    bin is null)
                    return Outcome<bool>.Failure(ApplicationErrorCode.Unsupported);

                var held = WindowsFileSystemReader.ReadHandleEntry(file, expected.Path, canonical: true);
                if (!Matches(held, expected)) return Outcome<bool>.Failure(ApplicationErrorCode.StaleState);
                var visible = new WindowsFileSystemReader().GetCanonicalEntryAsync(expected.Path, cancellationToken)
                    .GetAwaiter().GetResult();
                if (!Matches(visible, expected)) return Outcome<bool>.Failure(ApplicationErrorCode.StaleState);
                cancellationToken.ThrowIfCancellationRequested();
                if (DateTimeOffset.UtcNow >= removal.ExpiresUtc)
                    return Outcome<bool>.Failure(ApplicationErrorCode.StaleState);

                result = transfer.RecycleItem(source, bin, 0, out recycled);
                var moved = WindowsFileSystemReader.ReadHandleEntry(file, expected.Path, canonical: true);
                var recycleRoot = Path.Combine(Path.GetPathRoot(expected.Path)!, "$Recycle.Bin") + Path.DirectorySeparatorChar;
                movedIntoBin = moved.Value is { Kind: FileSystemEntryKind.File, IsReparsePoint: false } entry &&
                    entry.Fingerprint == expected.Fingerprint &&
                    entry.Path.StartsWith(recycleRoot, StringComparison.OrdinalIgnoreCase);
            }

            var remaining = new WindowsFileSystemReader().GetCanonicalEntryAsync(expected.Path, CancellationToken.None)
                .GetAwaiter().GetResult();
            if (remaining.Error?.Code == ApplicationErrorCode.MissingPath)
                return Outcome<bool>.Success(result >= 0 && (recycled is not null || movedIntoBin));
            if (result != 0 && Matches(remaining, expected))
                return Outcome<bool>.Failure(ApplicationErrorCode.Unavailable);
            return Outcome<bool>.Success(false);
        }
        catch (COMException)
        {
            return Outcome<bool>.Success(false);
        }
        finally
        {
            Release(recycled);
            Release(bin);
            Release(transfer);
            Release(parent);
            Release(source);
            while (handles.TryPop(out var handle)) handle.Dispose();
            CoUninitialize();
        }
    }

    private static bool Matches(Outcome<FileSystemEntry> observed, FileSystemEntry expected) =>
        observed.IsSuccess && observed.Value!.Path == expected.Path && !observed.Value.IsReparsePoint &&
        observed.Value.Kind == FileSystemEntryKind.File && observed.Value.Fingerprint == expected.Fingerprint;

    private static bool IsSameShellPath(IShellItem item, string expected)
    {
        if (item.GetDisplayName(FileSystemPath, out var name) != 0) return false;
        try { return string.Equals(Marshal.PtrToStringUni(name), expected, StringComparison.Ordinal); }
        finally { Marshal.FreeCoTaskMem(name); }
    }

    [SupportedOSPlatform("windows")]
    private static void Release(object? value)
    {
        if (value is not null) Marshal.ReleaseComObject(value);
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(IntPtr reserved, uint options);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, in Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderItem(in Guid folder, uint flags, IntPtr token, in Guid interfaceId,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr bindContext, in Guid handler, in Guid interfaceId,
            [MarshalAs(UnmanagedType.Interface)] out ITransferSource? result);
        [PreserveSig] int GetParent([MarshalAs(UnmanagedType.Interface)] out IShellItem? parent);
        [PreserveSig] int GetDisplayName(uint kind, out IntPtr name);
    }

    [ComImport, Guid("00ADB003-BDE9-45C6-8E29-D09F9353E108"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITransferSource
    {
        [PreserveSig] int Advise(IntPtr sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetProperties(IntPtr properties);
        [PreserveSig] int OpenItem(IShellItem item, uint flags, in Guid interfaceId, out IntPtr opened);
        [PreserveSig] int MoveItem(IShellItem source, IShellItem destination,
            [MarshalAs(UnmanagedType.LPWStr)] string name, uint flags, out IShellItem? moved);
        [PreserveSig] int RecycleItem(IShellItem source, IShellItem destination, uint flags, out IShellItem? recycled);
    }
}
