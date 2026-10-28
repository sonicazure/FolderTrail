using System;
using System.IO;

namespace FolderTrail;

internal static class AccessPolicy
{
    internal static Preferences Current { get; set; } = new();
    internal static bool Allows(string path) => Current.TestOnly ? Demo.IsAllowed(path) : IsPlainLocalPath(path);
    internal static bool IsPlainLocalPath(string path)
    {
        try
        {
            string full = Path.GetFullPath(path);
            if (full.Length < 3 || full[1] != ':' || !Path.IsPathFullyQualified(full)) return false;
            var drive = new DriveInfo(Path.GetPathRoot(full)!);
            if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) return false;
            for (string? item = full; item != null; item = Path.GetDirectoryName(item))
                if ((File.Exists(item) || Directory.Exists(item)) && (File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0) return false;
            return true;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }
}
