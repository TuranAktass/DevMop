using System.ComponentModel;
using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using DevMop.Application.Contracts;
using DevMop.Application.Safety;
using DevMop.Domain;
using Microsoft.Win32.SafeHandles;

namespace DevMop.Platform.Windows;

/// <summary>Read-only Windows metadata adapter. It never traverses a final reparse point.</summary>
public sealed class WindowsFileSystemReader : IReadOnlyFileSystem, ICleanupIdentityReader, IGitIndexReader
{
    private const uint FileReadData = 0x0001;
    private const uint FileReadAttributes = 0x0080;
    private const uint ShareRead = 0x0001;
    private const uint ShareReadWriteDelete = 0x0007;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const uint Overlapped = 0x40000000;
    private const int MaximumTextBytes = 1024 * 1024;
    private const int FileStandardInfo = 1;
    private static readonly uint StandardInfoSize = (uint)Marshal.SizeOf<StandardInformation>();

    public ValueTask<Outcome<FileSystemEntry>> GetEntryAsync(string path, CancellationToken cancellationToken) =>
        ReadEntryAsync(path, false, cancellationToken);

    public ValueTask<Outcome<FileSystemEntry>> GetCanonicalEntryAsync(string path, CancellationToken cancellationToken) =>
        ReadEntryAsync(path, true, cancellationToken);

    private static ValueTask<Outcome<FileSystemEntry>> ReadEntryAsync(string path, bool canonical,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path))
            return ValueTask.FromResult(Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.InvalidInput));
        if (!OperatingSystem.IsWindows())
            return ValueTask.FromResult(Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.Unsupported));

        try
        {
            using var handle = Open(path, FileReadAttributes);
            if (handle.IsInvalid)
                return ValueTask.FromResult(Outcome<FileSystemEntry>.Failure(MapWin32(Marshal.GetLastWin32Error())));
            return ValueTask.FromResult(ReadHandleEntry(handle, path, canonical));
        }
        catch (ArgumentException)
        {
            return ValueTask.FromResult(Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.InvalidInput));
        }
        catch (IOException)
        {
            return ValueTask.FromResult(Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.IoFailure));
        }
    }

    internal static Outcome<FileSystemEntry> ReadHandleEntry(SafeFileHandle handle, string path, bool canonical)
    {
        if (!GetFileInformationByHandle(handle, out var info))
            return Outcome<FileSystemEntry>.Failure(MapWin32(Marshal.GetLastWin32Error()));
        var attributes = (FileAttributes)info.Attributes;
        bool isDirectory = (attributes & FileAttributes.Directory) != 0;
        bool isReparse = (attributes & FileAttributes.ReparsePoint) != 0;
        long length = isDirectory || isReparse ? 0 : (long)(((ulong)info.FileSizeHigh << 32) | info.FileSizeLow);
        var modified = DateTimeOffset.FromFileTime(info.LastWriteTime.ToLong()).ToUniversalTime();
        var fingerprint = new FileFingerprint(
            $"{info.VolumeSerialNumber:X8}:{info.FileIndexHigh:X8}{info.FileIndexLow:X8}", length, modified);
        var resolvedPath = Path.GetFullPath(path);
        if (canonical && !isReparse)
        {
            var resolved = ReadCanonicalPath(handle);
            if (!resolved.IsSuccess) return Outcome<FileSystemEntry>.Failure(resolved.Error!.Code);
            resolvedPath = resolved.Value!;
        }
        long? allocated = !isDirectory && !isReparse &&
            GetFileInformationByHandleEx(handle, FileStandardInfo, out var standard, StandardInfoSize) &&
            standard.AllocationSize >= 0 ? standard.AllocationSize : null;
        return Outcome<FileSystemEntry>.Success(new FileSystemEntry(resolvedPath,
            isDirectory ? FileSystemEntryKind.Directory : FileSystemEntryKind.File,
            isReparse, new StorageSize(length, allocated), fingerprint));
    }

    internal static Outcome<string> ReadCanonicalPath(SafeFileHandle handle)
    {
        const string ExtendedPrefix = @"\\?\";
        const int MaximumPathCharacters = 32_768;
        var buffer = new StringBuilder(512);
        uint length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0) return Outcome<string>.Failure(MapWin32(Marshal.GetLastWin32Error()));
        if (length >= MaximumPathCharacters) return Outcome<string>.Failure(ApplicationErrorCode.SafetyBlocked);
        if (length >= buffer.Capacity)
        {
            buffer.EnsureCapacity(checked((int)length + 1));
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
            if (length == 0) return Outcome<string>.Failure(MapWin32(Marshal.GetLastWin32Error()));
            if (length >= buffer.Capacity) return Outcome<string>.Failure(ApplicationErrorCode.StaleState);
        }
        var fullName = buffer.ToString();
        return fullName.StartsWith(ExtendedPrefix, StringComparison.Ordinal) && fullName.Length >= 7 &&
            char.IsAsciiLetter(fullName[4]) && fullName[5] == ':' && fullName[6] == '\\'
            ? Outcome<string>.Success(Path.TrimEndingDirectorySeparator(fullName[ExtendedPrefix.Length..]))
            : Outcome<string>.Failure(ApplicationErrorCode.SafetyBlocked);
    }

    public async ValueTask<Outcome<byte[]>> ReadGitIndexAsync(string path, CancellationToken cancellationToken)
    {
        const int MaximumIndexBytes = 16 * 1024 * 1024;
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return Outcome<byte[]>.Failure(ApplicationErrorCode.Unsupported);
        try
        {
            // Share with readers only while taking a bounded snapshot of the index.
            using var handle = Open(path, FileReadData | FileReadAttributes, asynchronous: true, shareMode: ShareRead);
            if (handle.IsInvalid) return Outcome<byte[]>.Failure(MapWin32(Marshal.GetLastWin32Error()));
            if (!GetFileInformationByHandle(handle, out var info))
                return Outcome<byte[]>.Failure(MapWin32(Marshal.GetLastWin32Error()));
            var attributes = (FileAttributes)info.Attributes;
            if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return Outcome<byte[]>.Failure(ApplicationErrorCode.SafetyBlocked);
            var canonical = ReadCanonicalPath(handle);
            if (!canonical.IsSuccess) return Outcome<byte[]>.Failure(canonical.Error!.Code);
            if (!string.Equals(canonical.Value, path, StringComparison.Ordinal))
                return Outcome<byte[]>.Failure(ApplicationErrorCode.SafetyBlocked);
            if (info.FileSizeHigh != 0 || info.FileSizeLow > MaximumIndexBytes)
                return Outcome<byte[]>.Failure(ApplicationErrorCode.Unavailable);

            var bytes = new byte[info.FileSizeLow];
            await using var stream = new FileStream(handle, FileAccess.Read, 4096, isAsync: true);
            await stream.ReadExactlyAsync(bytes, cancellationToken);
            return Outcome<byte[]>.Success(bytes);
        }
        catch (Exception exception) when (IsExpectedIo(exception))
        {
            return Outcome<byte[]>.Failure(Map(exception));
        }
    }

    public async IAsyncEnumerable<Outcome<FileSystemEntry>> EnumerateChildrenAsync(string directoryPath,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var parent = await GetEntryAsync(directoryPath, cancellationToken);
        if (!parent.IsSuccess)
        {
            yield return Outcome<FileSystemEntry>.Failure(parent.Error!.Code);
            yield break;
        }
        if (parent.Value!.Kind != FileSystemEntryKind.Directory)
        {
            yield return Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.InvalidInput);
            yield break;
        }
        if (parent.Value.IsReparsePoint)
        {
            yield return Outcome<FileSystemEntry>.Failure(ApplicationErrorCode.SafetyBlocked);
            yield break;
        }

        IEnumerator<string>? enumerator = null;
        ApplicationErrorCode? openError = null;
        try { enumerator = Directory.EnumerateFileSystemEntries(directoryPath).GetEnumerator(); }
        catch (Exception exception) when (IsExpectedIo(exception)) { openError = Map(exception); }
        if (openError is not null)
        {
            yield return Outcome<FileSystemEntry>.Failure(openError.Value);
            yield break;
        }

        var activeEnumerator = enumerator!;
        using (activeEnumerator)
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string? child = null;
                bool hasChild = false;
                ApplicationErrorCode? readError = null;
                try
                {
                    hasChild = activeEnumerator.MoveNext();
                    if (hasChild) child = activeEnumerator.Current;
                }
                catch (Exception exception) when (IsExpectedIo(exception)) { readError = Map(exception); }
                if (readError is not null)
                {
                    yield return Outcome<FileSystemEntry>.Failure(readError.Value);
                    yield break;
                }
                if (!hasChild) yield break;
                yield return await GetEntryAsync(child!, cancellationToken);
            }
        }
    }

    public async ValueTask<Outcome<string>> ReadTextAsync(string path, int maxBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(path) || maxBytes is <= 0 or > MaximumTextBytes)
            return Outcome<string>.Failure(ApplicationErrorCode.InvalidInput);
        if (!OperatingSystem.IsWindows()) return Outcome<string>.Failure(ApplicationErrorCode.Unsupported);

        SafeFileHandle handle;
        try { handle = Open(path, FileReadData | FileReadAttributes, asynchronous: true); }
        catch (ArgumentException) { return Outcome<string>.Failure(ApplicationErrorCode.InvalidInput); }
        catch (IOException) { return Outcome<string>.Failure(ApplicationErrorCode.IoFailure); }
        using (handle)
        {
            if (handle.IsInvalid) return Outcome<string>.Failure(MapWin32(Marshal.GetLastWin32Error()));
            if (!GetFileInformationByHandle(handle, out var info))
                return Outcome<string>.Failure(MapWin32(Marshal.GetLastWin32Error()));
            var attributes = (FileAttributes)info.Attributes;
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                return Outcome<string>.Failure(ApplicationErrorCode.SafetyBlocked);
            if ((attributes & FileAttributes.Directory) != 0)
                return Outcome<string>.Failure(ApplicationErrorCode.InvalidInput);
            long length = (long)(((ulong)info.FileSizeHigh << 32) | info.FileSizeLow);
            if (length > maxBytes) return Outcome<string>.Failure(ApplicationErrorCode.InvalidInput);

            try
            {
                await using var stream = new FileStream(handle, FileAccess.Read, 4096, isAsync: true);
                var buffer = ArrayPool<byte>.Shared.Rent(maxBytes + 1);
                try
                {
                    int total = 0;
                    while (total <= maxBytes)
                    {
                        int read = await stream.ReadAsync(buffer.AsMemory(total, maxBytes + 1 - total), cancellationToken);
                        if (read == 0) break;
                        total += read;
                    }
                    if (total > maxBytes) return Outcome<string>.Failure(ApplicationErrorCode.InvalidInput);
                    return Outcome<string>.Success(new UTF8Encoding(false, true).GetString(buffer, 0, total));
                }
                finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
            }
            catch (OperationCanceledException) { throw; }
            catch (DecoderFallbackException) { return Outcome<string>.Failure(ApplicationErrorCode.InvalidInput); }
            catch (Exception exception) when (IsExpectedIo(exception))
            {
                return Outcome<string>.Failure(Map(exception));
            }
        }
    }

    private static SafeFileHandle Open(string path, uint access, bool asynchronous = false,
        uint shareMode = ShareReadWriteDelete) => CreateFileW(path, access,
        shareMode, IntPtr.Zero, OpenExisting,
        OpenReparsePoint | BackupSemantics | (asynchronous ? Overlapped : 0), IntPtr.Zero);

    private static bool IsExpectedIo(Exception exception) => exception is IOException or UnauthorizedAccessException or Win32Exception;

    private static ApplicationErrorCode Map(Exception exception) => exception switch
    {
        FileNotFoundException or DirectoryNotFoundException => ApplicationErrorCode.MissingPath,
        UnauthorizedAccessException => ApplicationErrorCode.AccessDenied,
        Win32Exception win32 => MapWin32(win32.NativeErrorCode),
        _ => ApplicationErrorCode.IoFailure
    };

    private static ApplicationErrorCode MapWin32(int error) => error switch
    {
        2 or 3 => ApplicationErrorCode.MissingPath,
        5 or 32 => ApplicationErrorCode.AccessDenied,
        87 or 123 => ApplicationErrorCode.InvalidInput,
        _ => ApplicationErrorCode.IoFailure
    };

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle,
        out ByHandleFileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass,
        out StandardInformation information, uint size);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint length, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInformation
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime
    {
        public uint Low;
        public uint High;
        public long ToLong() => (long)(((ulong)High << 32) | Low);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint Attributes;
        public FileTime CreationTime;
        public FileTime LastAccessTime;
        public FileTime LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }
}
