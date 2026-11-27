using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DigDoss;

internal static partial class WindowsFiles
{
    private const uint ReadAttributes = 0x80;
    private const uint GenericRead = 0x80000000;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFile(string path, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out AttributeTag info, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag
    {
        public uint Attributes;
        public uint ReparseTag;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetStandardInfo(SafeFileHandle handle, int infoClass, out StandardInfo info, uint size);

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo
    {
        public long AllocationSize;
        public long EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending;
        public byte Directory;
    }

    internal static (SafeFileHandle Handle, FileAttributes Attributes) Open(string path, bool directory)
    {
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) path = path.TrimEnd('\\');
        var handle = CreateFile(path, directory ? ReadAttributes : GenericRead,
            (uint)(directory ? FileShare.ReadWrite : FileShare.Read | FileShare.Delete), 0, OpenExisting,
            OpenReparsePoint | (directory ? BackupSemantics : 0), 0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw error switch
            {
                2 => new FileNotFoundException(),
                3 => new DirectoryNotFoundException(),
                5 => new UnauthorizedAccessException(),
                _ => new IOException("Windows kan het dossierpad niet openen.", new Win32Exception(error))
            };
        }
        if (!GetFileInformationByHandleEx(handle, 9, out var info, 8))
        {
            handle.Dispose();
            throw new ShareException();
        }
        return (handle, (FileAttributes)info.Attributes);
    }

    internal static FileStream? OpenPhotoOrDocument(string path, bool publicFile)
    {
        var (handle, attributes) = Open(path, directory: false);
        var blocked = FileAttributes.ReparsePoint | FileAttributes.Directory;
        if (publicFile) blocked |= FileAttributes.Hidden | FileAttributes.System;
        var allowed = (attributes & blocked) == 0;
        StandardInfo info = default;
        if (allowed && !GetStandardInfo(handle, 1, out info, (uint)Marshal.SizeOf<StandardInfo>()))
        {
            handle.Dispose();
            throw new ShareException();
        }
        if (!allowed || info.NumberOfLinks > 1)
        {
            handle.Dispose();
            if (publicFile) return null;
            throw new ShareException();
        }
        try { return new FileStream(handle, FileAccess.Read); }
        catch { handle.Dispose(); throw; }
    }
}
