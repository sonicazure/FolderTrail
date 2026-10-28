using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using FolderTrail.Core;

namespace FolderTrail;

internal sealed record DesktopHit(string Path, ScreenRect Bounds, string? Error = null);
internal sealed record FolderTarget(string Path, string? Error = null);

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
                    var target = ResolveName(name);
                    if (target == null) return null;
                    var rect = element.Current.BoundingRectangle;
                    if (rect.IsEmpty) return null;
                    return new(target.Path, new(rect.X, rect.Y, rect.Width, rect.Height), target.Error);
                }
                element = TreeWalker.ControlViewWalker.GetParent(element);
            }
        }
        catch (Exception error) { Paths.Log("Desktop hit: " + error.Message); }
        return null;
    }

    private static FolderTarget? ResolveName(string name, bool forDrop = false)
    {
        foreach (string desktop in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) })
        {
            string directory = Path.Combine(desktop, name);
            bool inspect = forDrop ? AccessPolicy.IsPlainLocalPath(directory) : AccessPolicy.Allows(directory);
            if (forDrop && !inspect) return new(directory, "此版本暂时只处理普通本地文件夹");
            if (inspect && Directory.Exists(directory)) return new(Path.GetFullPath(directory));
            string link = File.Exists(directory) && directory.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? directory : directory + ".lnk";
            if (!File.Exists(link)) continue;
            var target = ResolveShortcut(link, forDrop);
            if (target != null) return target;
        }
        return null;
    }
    internal static FolderTarget? ResolveShortcut(string link, bool forDrop = false)
    {
        object? shellObject = null, shortcutObject = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null) return null;
            dynamic shell = Activator.CreateInstance(type)!; shellObject = shell;
            dynamic shortcut = shell.CreateShortcut(link); shortcutObject = shortcut;
            string target = Environment.ExpandEnvironmentVariables((string)shortcut.TargetPath);
            if (string.IsNullOrWhiteSpace(target) || !Path.IsPathFullyQualified(target)) return null;
            target = Path.GetFullPath(target);
            if (!forDrop && AccessPolicy.Current.TestOnly && !Demo.IsAllowed(target)) return null;
            // Reject remote and reparse targets before Directory.Exists can wait on a network share.
            if (!AccessPolicy.IsPlainLocalPath(target)) return new(target, "此版本暂时只展开普通本地文件夹");
            if (Directory.Exists(target)) return new(target);
            if (File.Exists(target)) return null;
            return new(target, "找不到此快捷方式的文件夹目标");
        }
        catch (Exception error) when (error is COMException or IOException or ArgumentException)
        {
            Paths.Log("Shortcut: " + error.Message);
            return AccessPolicy.Current.TestOnly && !Demo.IsAllowed(link) ? null : new(link, "这个快捷方式暂时无法读取");
        }
        finally
        {
            if (shortcutObject != null) Marshal.FinalReleaseComObject(shortcutObject);
            if (shellObject != null) Marshal.FinalReleaseComObject(shellObject);
        }
    }
    internal static string? DropTarget(ScreenPoint point)
    {
        if (!Native.IsDesktop(point)) return null;
        try
        {
            AutomationElement? element = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
            for (int index = 0; index < 5 && element != null; index++)
            {
                if (element.Current.ControlType == ControlType.ListItem) return ResolveName(element.Current.Name, true)?.Path;
                element = TreeWalker.ControlViewWalker.GetParent(element);
            }
            return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }
        catch (Exception error) { Paths.Log("Desktop drop target: " + error.Message); return null; }
    }
}
