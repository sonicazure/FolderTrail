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
            if (!Path.IsPathFullyQualified(path)) return false;
            string full = Path.GetFullPath(path);
            if (full.Length < 3 || full[1] != ':' || !Path.IsPathFullyQualified(full)) return false;
            var drive = new DriveInfo(Path.GetPathRoot(full)!);
            if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) return false;
            // Inspect from the drive toward the leaf, so a linked ancestor is rejected before its children are probed.
            string item = Path.GetPathRoot(full)!;
            foreach (string segment in full[item.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
            {
                item = Path.Combine(item, segment);
                try { if ((File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0) return false; }
                catch (Exception missing) when (missing is FileNotFoundException or DirectoryNotFoundException) { break; }
            }
            return true;
        }
        catch (Exception error) when (error is IOException or ArgumentException or UnauthorizedAccessException) { return false; }
    }
}
