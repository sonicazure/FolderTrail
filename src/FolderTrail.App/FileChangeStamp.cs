using System;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FolderTrail;

// Read-only file identity and change metadata. Unsupported file systems use the content-hash fallback.
internal static class FileChangeStamp
{
    [StructLayout(LayoutKind.Sequential)] private struct BasicInfo
    {
        internal long CreationTime, LastAccessTime, LastWriteTime, ChangeTime;
        internal uint Attributes;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IdentityInfo { internal ulong Volume, Low, High; }
    [StructLayout(LayoutKind.Sequential)] private struct UsnVersions { internal ushort Minimum, Maximum; }
    [StructLayout(LayoutKind.Sequential)] private struct StandardInfo
    {
        internal long AllocationSize, EndOfFile;
        internal uint NumberOfLinks;
        internal byte DeletePending, Directory;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool ReadBasic(SafeFileHandle file, int kind, out BasicInfo info, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool ReadIdentity(SafeFileHandle file, int kind, out IdentityInfo info, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    private static extern bool ReadStandard(SafeFileHandle file, int kind, out StandardInfo info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle file, uint code, ref UsnVersions input, uint inputSize, [Out] byte[] output, uint outputSize, out uint returned, nint overlapped);

    internal static bool TryRead(string path, out string stamp)
    {
        stamp = "";
        // Brief shared-read snapshot. An existing data writer forces the content fallback.
        // FILE_READ_DATA | FILE_READ_ATTRIBUTES, SHARE_READ | SHARE_DELETE, OPEN_EXISTING.
        using var handle = CreateFile(path, 0x81, 5, 0, 3, 0x02200000, 0);
        if (handle.IsInvalid || !ReadBasic(handle, 0, out var basic, (uint)Marshal.SizeOf<BasicInfo>()) ||
            !ReadIdentity(handle, 18, out var identity, (uint)Marshal.SizeOf<IdentityInfo>()) ||
            !ReadStandard(handle, 1, out var standard, (uint)Marshal.SizeOf<StandardInfo>()) ||
            basic.ChangeTime <= 0 || basic.LastWriteTime <= 0 || (identity.Low == 0 && identity.High == 0)) return false;
        var versions = new UsnVersions { Minimum = 2, Maximum = 3 };
        byte[] record = new byte[4096];
        // Read the existing per-file journal state; never enable or alter a volume journal.
        if (!DeviceIoControl(handle, 0x000900eb, ref versions, 4, record, (uint)record.Length, out uint returned, 0) || returned < 8) return false;
        int offset = BitConverter.ToUInt16(record, 4) switch { 2 => 24, 3 => 40, _ => -1 };
        if (offset < 0 || returned < offset + 8 || BitConverter.ToUInt32(record, 0) > returned) return false;
        long usn = BitConverter.ToInt64(record, offset);
        if (usn <= 0) return false;
        // Last access changes during ordinary reads and is deliberately excluded.
        stamp = $"{identity.Volume:X}:{identity.Low:X}:{identity.High:X}:{basic.CreationTime:X}:{basic.LastWriteTime:X}:{basic.ChangeTime:X}:{basic.Attributes:X}:{standard.EndOfFile:X}:{usn:X}";
        return true;
    }
}
