using System;
using System.IO;
using FolderTrail.Core;

namespace FolderTrail;

internal static class StartupManager
{
    private const string ShortcutFileName = "FolderTrail.lnk";

    internal static string ShortcutPath
        => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), ShortcutFileName);

    internal static bool IsEnabled()
    {
        try
        {
            string path = ShortcutPath;
            return File.Exists(path);
        }
        catch { return false; }
    }

    internal static (bool Ok, string Message) SetEnabled(bool enabled)
    {
        try
        {
            string path = ShortcutPath;
            if (enabled)
            {
                string? exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
                    return (false, I18n.T("error.startupPathMissing"));
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                ShellLinks.Create(path, exe, Path.GetDirectoryName(exe) ?? "", I18n.T("app.startupShortcutDesc"), "--silent");
                return (true, I18n.T("error.startupEnabled"));
            }

            if (File.Exists(path))
            {
                string full = Path.GetFullPath(path);
                string startupDir = Path.GetFullPath(Environment.GetFolderPath(Environment.SpecialFolder.Startup));
                if (FileOperations.IsInside(full, startupDir) && Path.GetFileName(full).Equals(ShortcutFileName, StringComparison.OrdinalIgnoreCase))
                    File.Delete(full);
            }
            return (true, I18n.T("error.startupDisabled"));
        }
        catch (Exception error)
        {
            Paths.Log("StartupManager: " + error.Message);
            return (false, I18n.F("error.startupFailed", error.Message));
        }
    }
}
