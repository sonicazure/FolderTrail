using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace FolderTrail;

internal static class Paths
{
    internal static string Data => Path.Combine(AppContext.BaseDirectory, "data");
    internal static string ProjectRoot
    {
        get
        {
            for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory != null; directory = directory.Parent)
                if (File.Exists(Path.Combine(directory.FullName, ".foldertrail-project"))) return directory.FullName;
            return AppContext.BaseDirectory;
        }
    }
    internal static string DemoRoot => Path.Combine(ProjectRoot, "test-data", "径览测试资料");
    internal static void Log(string message)
    {
        try { Directory.CreateDirectory(Data); File.AppendAllText(Path.Combine(Data, "FolderTrail.log"), DateTimeOffset.Now.ToString("O") + " " + message + Environment.NewLine); }
        catch (IOException) { }
    }
    internal static void WriteAtomic(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(temporary, content); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

internal sealed class Preferences
{
    public int HoverMilliseconds { get; set; } = 500;
    public int HoldMilliseconds { get; set; } = 700;
    public bool DirectionGestures { get; set; } = true;
    public bool Grid { get; set; }
    public double PanelWidth { get; set; } = 288;
    public double PanelMaxHeight { get; set; } = 440;
    public int GridColumns { get; set; } = 4;
    public string Theme { get; set; } = "System";
    public bool Animations { get; set; } = true;
    public int AnimationMilliseconds { get; set; } = 190;
    public string SortBy { get; set; } = "Name";
    public bool SortDescending { get; set; }
    public bool TestOnly { get; set; } = true;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    internal static Preferences Load()
    {
        try
        {
            string path = Path.Combine(Paths.Data, "settings.json");
            var settings = File.Exists(path) ? JsonSerializer.Deserialize<Preferences>(File.ReadAllText(path), Json) ?? new() : new();
            settings.HoverMilliseconds = Math.Clamp(settings.HoverMilliseconds, 150, 2000);
            settings.HoldMilliseconds = Math.Clamp(settings.HoldMilliseconds, 350, 2500);
            settings.PanelWidth = Math.Clamp(settings.PanelWidth, 240, 420);
            settings.PanelMaxHeight = Math.Clamp(settings.PanelMaxHeight, 240, 620);
            settings.GridColumns = 4;
            settings.AnimationMilliseconds = Math.Clamp(settings.AnimationMilliseconds, 80, 350);
            if (settings.Theme != "Light" && settings.Theme != "Dark") settings.Theme = "System";
            if (settings.SortBy != "Modified" && settings.SortBy != "Type" && settings.SortBy != "Size") settings.SortBy = "Name";
            return settings;
        }
        catch (Exception error) { Paths.Log("Settings load: " + error.Message); return new(); }
    }
    internal void Save() => Paths.WriteAtomic(Path.Combine(Paths.Data, "settings.json"), JsonSerializer.Serialize(this, Json));
}

internal static class Palette
{
    internal static string Theme { get; set; } = "System";
    private static bool? _systemDark;
    internal static bool Dark => Theme == "Dark" || (Theme != "Light" && (_systemDark ??= ReadSystemDark()));
    internal static void Refresh() => _systemDark = null;
    private static bool ReadSystemDark()
    {
        try { return Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1)) == 0; } catch { return false; }
    }
    internal static Brush Background => ColorBrush(Dark ? "#242321" : "#FFFEFB");
    internal static Brush Foreground => new SolidColorBrush(Dark ? Color.FromRgb(244, 244, 244) : Color.FromRgb(28, 28, 28));
    internal static Brush Muted => new SolidColorBrush(Dark ? Color.FromRgb(177, 177, 177) : Color.FromRgb(100, 100, 100));
    internal static Brush Border => ColorBrush(Dark ? "#554B3C" : "#DCCEBA");
    internal static Brush Header => ColorBrush(Dark ? "#302B23" : "#FFF4E5");
    internal static Brush Accent => ColorBrush(Dark ? "#E6B768" : "#E6AE43");
    internal static Brush BranchFill => ColorBrush(Dark ? "#55412A" : "#F1DCC0");
    internal static Brush HoverFill => ColorBrush(Dark ? "#39352F" : "#F6EFE6");
    internal static Brush SelectionFill => ColorBrush(Dark ? "#334C64" : "#DDEBFA");
    internal static Brush ScrollThumb => ColorBrush(Dark ? "#766B5C" : "#CDBDA5");
    private static Brush ColorBrush(string value) { var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(value)!; brush.Freeze(); return brush; }
}

internal sealed record FileEntry(string FullPath, string Name, bool IsDirectory, ImageSource? Icon, DateTime Modified = default, long Length = 0);

internal static class ShellIcons
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO { public nint Icon; public int Index; public uint Attributes; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    internal static ImageSource? For(string path, bool folder)
    {
        string key = folder ? "<folder>" : Path.GetExtension(path).ToLowerInvariant();
        return Cache.GetOrAdd(key, _ =>
        {
            var info = new SHFILEINFO();
            SHGetFileInfo(folder ? "folder" : "sample" + key, folder ? 0x10u : 0x80u, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 | 0x1 | 0x10);
            if (info.Icon == 0) return null;
            try { var image = Imaging.CreateBitmapSourceFromHIcon(info.Icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); image.Freeze(); return image; }
            finally { DestroyIcon(info.Icon); }
        });
    }
}

internal static class Demo
{
    internal const string ShortcutName = "FolderTrail 测试入口";
    internal static void Ensure()
    {
        string root = Paths.DemoRoot;
        Directory.CreateDirectory(root);
        string[] branches = ["01 项目资料/01 研究计划/01 第一轮材料", "01 项目资料/01 研究计划/02 第二轮材料", "01 项目资料/02 参考资料/01 文献摘录", "02 阅读与笔记/01 待读/01 本周"];
        foreach (string branch in branches)
        {
            string directory = Path.Combine(root, branch.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(directory);
            Seed(directory, 24);
        }
        Seed(root, 28);
        Seed(Path.Combine(root, "01 项目资料"), 22);
        Seed(Path.Combine(root, "01 项目资料", "01 研究计划"), 22);
        WriteIfMissing(Path.Combine(root, "使用说明.txt"), "这些是 FolderTrail 专用测试文件。\r\n可用它们测试四层展开、定向拖动、滚动和自动隐藏后的恢复。\r\n原型阶段尚未开放移动、删除和重命名。\r\n");
    }
    private static void Seed(string directory, int count)
    {
        Directory.CreateDirectory(directory);
        for (int index = 1; index <= count; index++)
            WriteIfMissing(Path.Combine(directory, $"材料 {index:00} — 目录浏览与位置保留测试.txt"), $"FolderTrail 测试资料 {index:00}\r\n当前目录：{directory}\r\n这是自动生成的独立测试文件，不包含你的原始资料。\r\n");
        WriteIfMissing(Path.Combine(directory, "这是一份文件名比较长的示例文档，用来观察单行省略以及悬停查看完整文件名的效果.txt"), "用于验证完整文件名提示。\r\n");
    }
    private static void WriteIfMissing(string path, string text) { if (!File.Exists(path)) File.WriteAllText(path, text); }
    internal static bool IsAllowed(string path)
    {
        string root = Path.GetFullPath(Paths.DemoRoot).TrimEnd(Path.DirectorySeparatorChar);
        string full = Path.GetFullPath(path);
        if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        for (string? item = full; item != null && FileOperations.IsInside(item, root); item = Path.GetDirectoryName(item))
        {
            if ((File.Exists(item) || Directory.Exists(item)) && (File.GetAttributes(item) & FileAttributes.ReparsePoint) != 0) return false;
            if (item.Equals(root, StringComparison.OrdinalIgnoreCase)) break;
        }
        return true;
    }
    internal static void CreateShortcut()
    {
        string shortcutPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutName + ".lnk");
        if (File.Exists(shortcutPath)) return;
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("无法创建测试快捷方式。");
        dynamic shell = Activator.CreateInstance(type)!;
        object? shortcutObject = null;
        try
        {
            dynamic shortcut = shell.CreateShortcut(shortcutPath); shortcutObject = shortcut;
            shortcut.TargetPath = Paths.DemoRoot; shortcut.Description = "FolderTrail 专用测试目录"; shortcut.Save();
        }
        finally
        {
            if (shortcutObject != null) Marshal.FinalReleaseComObject(shortcutObject);
            Marshal.FinalReleaseComObject(shell);
        }
    }
}
