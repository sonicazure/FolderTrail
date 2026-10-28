using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using FolderTrail.Core;

namespace FolderTrail;

internal sealed record DesktopHit(string Path, ScreenRect Bounds);

internal static class DesktopResolver
{
    // UI Automation reads desktop icon geometry; it does not inject code into Explorer.
    internal static DesktopHit? Resolve(ScreenPoint point)
    {
        if (!Native.IsDesktop(point)) return null;
        try
        {
            AutomationElement? element = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
            for (int index = 0; index < 5 && element != null; index++)
            {
                if (element.Current.ControlType == ControlType.ListItem)
                {
                    string name = element.Current.Name;
                    string? path = ResolveName(name);
                    if (path == null || !AccessPolicy.Allows(path)) return null;
                    var rect = element.Current.BoundingRectangle;
                    if (rect.IsEmpty) return null;
                    return new(path, new(rect.X, rect.Y, rect.Width, rect.Height));
                }
                element = TreeWalker.ControlViewWalker.GetParent(element);
            }
        }
        catch (Exception error) { Paths.Log("Desktop hit: " + error.Message); }
        return null;
    }

    private static string? ResolveName(string name)
    {
        foreach (string desktop in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) })
        {
            string directory = Path.Combine(desktop, name);
            if (Directory.Exists(directory)) return Path.GetFullPath(directory);
            string link = File.Exists(directory) && directory.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? directory : directory + ".lnk";
            if (!File.Exists(link)) continue;
            object? shellObject = null, shortcutObject = null;
            try
            {
                var type = Type.GetTypeFromProgID("WScript.Shell");
                if (type == null) continue;
                dynamic shell = Activator.CreateInstance(type)!; shellObject = shell;
                dynamic shortcut = shell.CreateShortcut(link); shortcutObject = shortcut;
                string target = shortcut.TargetPath;
                if (Directory.Exists(target)) return Path.GetFullPath(target);
            }
            finally
            {
                if (shortcutObject != null) Marshal.FinalReleaseComObject(shortcutObject);
                if (shellObject != null) Marshal.FinalReleaseComObject(shellObject);
            }
        }
        return null;
    }
    internal static string? DropTarget(ScreenPoint point)
    {
        if (!Native.IsDesktop(point)) return null;
        try
        {
            AutomationElement? element = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
            for (int index = 0; index < 5 && element != null; index++)
            {
                if (element.Current.ControlType == ControlType.ListItem) return ResolveName(element.Current.Name);
                element = TreeWalker.ControlViewWalker.GetParent(element);
            }
            return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }
        catch (Exception error) { Paths.Log("Desktop drop target: " + error.Message); return null; }
    }
}
