using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using DevMop.Testing;
using Microsoft.Win32.SafeHandles;

namespace DevMop.Platform.Tests;

internal static class WindowsJunctionFixture
{
    private const uint GenericWrite = 0x40000000;
    private const uint OpenExisting = 3;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint MountPointTag = 0xA0000003;

    public static string Create(TempSandbox source, string relativeLink, TempSandbox target)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var link = source.Resolve(relativeLink);
        if (Directory.Exists(link) || File.Exists(link)) throw new IOException("Junction fixture path already exists.");
        Directory.CreateDirectory(link);
        try
        {
            using var handle = CreateFileW(link, GenericWrite, 0, IntPtr.Zero, OpenExisting,
                OpenReparsePoint | BackupSemantics, IntPtr.Zero);
            if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());

            var targetPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.Root));
            var substitute = Encoding.Unicode.GetBytes(@"\??\" + targetPath);
            var print = Encoding.Unicode.GetBytes(targetPath);
            var dataLength = checked((ushort)(8 + substitute.Length + 2 + print.Length + 2));
            var buffer = new byte[8 + dataLength];
            Write32(buffer, 0, MountPointTag);
            Write16(buffer, 4, dataLength);
            Write16(buffer, 8, 0);
            Write16(buffer, 10, checked((ushort)substitute.Length));
            Write16(buffer, 12, checked((ushort)(substitute.Length + 2)));
            Write16(buffer, 14, checked((ushort)print.Length));
            substitute.CopyTo(buffer, 16);
            print.CopyTo(buffer, 16 + substitute.Length + 2);

            if (!DeviceIoControl(handle, FsctlSetReparsePoint, buffer, buffer.Length,
                IntPtr.Zero, 0, out _, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            if ((File.GetAttributes(link) & FileAttributes.ReparsePoint) == 0)
                throw new IOException("Junction fixture was not created as a reparse point.");
            return link;
        }
        catch
        {
            Directory.Delete(link, recursive: false);
            throw;
        }
    }

    private static void Write16(byte[] buffer, int offset, ushort value) =>
        BitConverter.GetBytes(value).CopyTo(buffer, offset);

    private static void Write32(byte[] buffer, int offset, uint value) =>
        BitConverter.GetBytes(value).CopyTo(buffer, offset);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint controlCode,
        byte[] inputBuffer, int inputBufferSize, IntPtr outputBuffer, int outputBufferSize,
        out int bytesReturned, IntPtr overlapped);
}
