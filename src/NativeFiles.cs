using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using FILETIME = System.Runtime.InteropServices.ComTypes.FILETIME;

namespace SkydiveRecovery;

internal static class NativeFiles
{
    private const uint MoveFileReplaceExisting = 0x00000001;
    private const uint MoveFileWriteThrough = 0x00000008;

    // Keep the directory itself open so a subsequent permission write by handle
    // cannot be redirected through a renamed path. Never request a privileged open.
    internal static SafeFileHandle HoldDirectory(string path, bool editAccess)
    {
        const uint readControl = 0x20000, writeDac = 0x40000, readAttributes = 0x80;
        const uint directory = 0x02000000, noFollow = 0x00200000;
        Recovery.CheckPath(path);
        string fullPath = LocalPath(path);
        var handle = CreateFileW(fullPath, readControl | readAttributes | (editAccess ? writeDac : 0u),
            editAccess ? FileShare.Read : FileShare.ReadWrite, IntPtr.Zero, FileMode.Open,
            directory | noFollow, IntPtr.Zero);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) ||
            ((FileAttributes)info.FileAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
        {
            handle.Dispose();
            throw new IOException("Could not verify an ordinary directory on the setup path.");
        }
        return handle;
    }

    internal static (ulong FileId, uint Volume, uint Links) Inspect(SafeFileHandle handle)
    {
        if (handle is null || handle.IsInvalid || handle.IsClosed ||
            !GetFileInformationByHandle(handle, out var info))
        {
            throw new IOException("Could not inspect the file.");
        }

        ulong fileId = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
        return (fileId, info.VolumeSerialNumber, info.NumberOfLinks);
    }

    internal static byte[] ReadOwnerAndAccess(SafeFileHandle handle)
    {
        const uint fileObject = 1, ownerAndDacl = 0x1 | 0x4;
        uint error = GetSecurityInfo(handle, fileObject, ownerAndDacl, out var owner,
            IntPtr.Zero, out var dacl, IntPtr.Zero, out var descriptor);
        if (error != 0 || descriptor == IntPtr.Zero)
            throw new IOException("Unable to read the original directory permissions.");
        try
        {
            uint length = GetSecurityDescriptorLength(descriptor);
            if (owner == IntPtr.Zero || dacl == IntPtr.Zero || length < 20 || length > 1024 * 1024)
                throw new IOException("Unsupported directory permissions.");
            var bytes = new byte[length];
            Marshal.Copy(descriptor, bytes, 0, bytes.Length);
            return bytes;
        }
        finally { LocalFree(descriptor); }
    }

    internal static void Replace(string staged, string destination)
    {
        // Require a same-volume rename. Never fall back to copying across volumes.
        if (!MoveFileExW(LocalPath(staged), LocalPath(destination), MoveFileReplaceExisting | MoveFileWriteThrough))
        {
            throw new IOException($"Could not replace the file (Windows error {Marshal.GetLastWin32Error()}).");
        }
    }

    internal static void LinkForTest(string alias, string file)
    {
        if (!CreateHardLinkW(LocalPath(alias), LocalPath(file), IntPtr.Zero))
        {
            throw new IOException("Could not create the test link.");
        }
    }

    // Normalise ordinary absolute drive paths before opting into extended Win32 lengths.
    internal static string LocalPath(string path)
    {
        if (!Path.IsPathFullyQualified(path) || Path.GetPathRoot(path)?.Length != 3 || path.Contains('\0'))
            throw new IOException("Expected an absolute local drive path.");
        return @"\\?\" + Path.GetFullPath(path);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public FILETIME CreationTime;
        public FILETIME LastAccessTime;
        public FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(
        SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share,
        IntPtr securityAttributes, FileMode mode, uint flags, IntPtr template);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetSecurityInfo(SafeFileHandle handle, uint type, uint requested,
        out IntPtr owner, IntPtr group, out IntPtr dacl, IntPtr sacl, out IntPtr descriptor);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetSecurityDescriptorLength(IntPtr descriptor);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFree(IntPtr memory);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string existing, string replacement, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string alias, string file, IntPtr attributes);
}
