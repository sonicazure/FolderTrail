using System;
using System.IO;
using System.Runtime.InteropServices;
using FolderTrail.Core;

namespace FolderTrail;

internal readonly record struct EntryMetadata(uint Attributes, uint ReparseTag, bool IsDirectory)
{
    internal ReparseKind ReparseKind => CloudPolicy.Classify(Attributes, ReparseTag, IsDirectory);
    internal bool IsCloudPlaceholder => ReparseKind == ReparseKind.CloudPlaceholder;
    internal bool IsUnsupportedReparse => ReparseKind == ReparseKind.UnsupportedLink;
}

internal static class AccessPolicy
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FileTime { public uint Low; public uint High; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FindData
    {
        public uint Attributes;
        public FileTime CreationTime;
        public FileTime LastAccessTime;
        public FileTime LastWriteTime;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint Reserved0;
        public uint Reserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string FileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
        public string AlternateFileName;
    }

    private static readonly nint InvalidHandle = new(-1);

    [DllImport("kernel32.dll", EntryPoint = "FindFirstFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint FindFirstFile(string path, out FindData data);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool FindClose(nint handle);

    internal static Preferences Current { get; set; } = new();

    internal static bool Allows(string path) => Allows(path, Current.TestOnly);

    internal static bool Allows(string path, bool testOnly) => testOnly ? Demo.IsAllowed(path) : IsPlainLocalPath(path);

    internal static bool AllowsFileOpen(string path) => Current.TestOnly ? Demo.IsAllowed(path) : IsPlainLocalPath(path, allowCloudPlaceholderFile: true);

    internal static bool TryReadMetadata(string path, out EntryMetadata metadata)
    {
        metadata = default;
        try
        {
            string trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if (trimmed.Length == 0 || trimmed.EndsWith(':')) return false;
            nint handle = FindFirstFile(trimmed, out var data);
            if (handle == InvalidHandle) return false;
            try
            {
                bool directory = (data.Attributes & CloudPolicy.AttributeDirectory) != 0;
                uint tag = (data.Attributes & CloudPolicy.AttributeReparsePoint) != 0 ? data.Reserved0 : 0;
                metadata = new(data.Attributes, tag, directory);
                return true;
            }
            finally { FindClose(handle); }
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool IsCloudPlaceholder(string path)
        => TryReadMetadata(path, out var metadata) && metadata.IsCloudPlaceholder;

    internal static bool IsAllowedReparseDirectory(string path)
        => TryReadMetadata(path, out var metadata) && metadata.IsDirectory && metadata.ReparseKind == ReparseKind.CloudSynced;

    internal static bool IsPlainLocalPath(string path, bool allowCloudPlaceholderFile = false)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path)) return false;
            string full = Path.GetFullPath(path);
            if (full.Length < 3 || full[1] != ':' || !Path.IsPathFullyQualified(full)) return false;
            var drive = new DriveInfo(Path.GetPathRoot(full)!);
            if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) return false;
            // Inspect from the drive toward the leaf, rejecting symlinks/junctions while permitting hydrated cloud sync folders (e.g. OneDrive).
            string item = Path.GetPathRoot(full)!;
            string[] segments = full[item.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
            for (int index = 0; index < segments.Length; index++)
            {
                item = Path.Combine(item, segments[index]);
                bool isLeaf = index == segments.Length - 1;
                if (!TryReadMetadata(item, out var metadata))
                {
                    try
                    {
                        uint raw = (uint)File.GetAttributes(item);
                        if ((raw & CloudPolicy.AttributeReparsePoint) != 0) return false;
                        bool dir = (raw & CloudPolicy.AttributeDirectory) != 0;
                        if (CloudPolicy.IsCloudPlaceholderAttributes(raw, dir))
                        {
                            if (isLeaf && !dir && allowCloudPlaceholderFile) return true;
                            return false;
                        }
                        continue;
                    }
                    catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException) { break; }
                }

                var kind = metadata.ReparseKind;
                if (kind == ReparseKind.UnsupportedLink) return false;
                if (kind == ReparseKind.CloudPlaceholder)
                {
                    if (isLeaf && !metadata.IsDirectory && allowCloudPlaceholderFile) return true;
                    return false;
                }
            }
            return true;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }
}
