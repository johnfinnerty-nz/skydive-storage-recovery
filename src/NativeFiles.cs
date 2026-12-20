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

    internal static void Replace(string staged, string destination)
    {
        // Require a same-volume rename. Never fall back to copying across volumes.
        if (!ValidPath(staged) || !ValidPath(destination) ||
            !MoveFileExW(staged, destination, MoveFileReplaceExisting | MoveFileWriteThrough))
        {
            throw new IOException($"Could not replace the file (Windows error {Marshal.GetLastWin32Error()}).");
        }
    }

    internal static void LinkForTest(string alias, string file)
    {
        if (!ValidPath(alias) || !ValidPath(file) ||
            !CreateHardLinkW(alias, file, IntPtr.Zero))
        {
            throw new IOException("Could not create the test link.");
        }
    }

    private static bool ValidPath(string path) =>
        !string.IsNullOrEmpty(path) && !path.Contains('\0');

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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool MoveFileExW(string existing, string replacement, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string alias, string file, IntPtr attributes);
}
