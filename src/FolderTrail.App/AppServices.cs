using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace FolderTrail;

internal static class Paths
{
    internal static string? CheckBase { get; set; }
    internal static string Data => Path.Combine(CheckBase ?? AppContext.BaseDirectory, "data");
    internal static string ProjectRoot
    {
        get => ResolveProjectRoot(AppContext.BaseDirectory);
    }
    internal static string ResolveProjectRoot(string baseDirectory)
    {
        var directory = new DirectoryInfo(baseDirectory);
        if (directory.Name.Equals("app", StringComparison.OrdinalIgnoreCase) && directory.Parent is { } parent && File.Exists(Path.Combine(parent.FullName, ".foldertrail-project"))) return parent.FullName;
        return directory.FullName;
    }
    internal static string DemoRoot => CheckBase == null ? Path.Combine(ProjectRoot, "test-data", "径览测试资料") : Path.Combine(CheckBase, "径览测试资料");
    internal static string DisplayName(string path)
    {
        string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? Path.GetPathRoot(path) ?? path : name;
    }
    internal static void Log(string message)
    {
        try { Directory.CreateDirectory(Data); File.AppendAllText(Path.Combine(Data, "FolderTrail.log"), DateTimeOffset.Now.ToString("O") + " " + message + Environment.NewLine); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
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
    public int HoldMilliseconds { get; set; } = 400;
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
    public bool ManualFoldersFirst { get; set; } = true;
    public Dictionary<string, string[]> ManualOrders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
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
            settings.ManualOrders = ManualOrder.Copy(settings.ManualOrders);
            return settings;
        }
        catch (Exception error) { Paths.Log("Settings load: " + error.Message); return new(); }
    }
    internal void Save() => Paths.WriteAtomic(Path.Combine(Paths.Data, "settings.json"), JsonSerializer.Serialize(this, Json));
    internal Preferences Copy() { var copy = (Preferences)MemberwiseClone(); copy.ManualOrders = ManualOrder.Copy(ManualOrders); return copy; }
}

internal static class Palette
{
    private static string _theme = "System";
    internal static string Theme { get => _theme; set { if (_theme != value) { _theme = value; Refresh(); } } }
    private static bool? _systemDark;
    private static readonly ThemeColors Colors = new();
    private static readonly ConcurrentDictionary<string, Brush> Brushes = new();
    internal static event Action? Changed;
    internal static bool Dark => Theme == "Dark" || (Theme != "Light" && (_systemDark ??= ReadSystemDark()));
    internal static void Refresh() { _systemDark = null; Colors.Notify(); Changed?.Invoke(); }
    private static bool ReadSystemDark()
    {
        try { return Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1)) == 0; } catch { return false; }
    }
    internal static Brush Background => For(nameof(ThemeColors.Background));
    internal static Brush Canvas => For(nameof(ThemeColors.Canvas));
    internal static Brush ControlFill => For(nameof(ThemeColors.ControlFill));
    internal static Brush Error => For(nameof(ThemeColors.Error));
    internal static Brush Foreground => For(nameof(ThemeColors.Foreground));
    internal static Brush Muted => For(nameof(ThemeColors.Muted));
    internal static Brush Border => For(nameof(ThemeColors.Border));
    internal static Brush Header => For(nameof(ThemeColors.Header));
    internal static Brush Accent => For(nameof(ThemeColors.Accent));
    internal static Brush BranchFill => For(nameof(ThemeColors.BranchFill));
    internal static Brush HoverFill => For(nameof(ThemeColors.HoverFill));
    internal static Brush SelectionFill => For(nameof(ThemeColors.SelectionFill));
    internal static Brush ScrollThumb => For(nameof(ThemeColors.ScrollThumb));
    private static Brush For(string name) => Brushes.GetOrAdd(name, property =>
    {
        var brush = new SolidColorBrush();
        // A bound brush remains live even after WPF seals a row or scrollbar style.
        BindingOperations.SetBinding(brush, SolidColorBrush.ColorProperty, new Binding(property) { Source = Colors, Mode = BindingMode.OneWay });
        return brush;
    });
    private sealed class ThemeColors : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        internal void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
        private static Color Choose(string dark, string light) => (Color)ColorConverter.ConvertFromString(Palette.Dark ? dark : light);
        public Color Background => Choose("#242321", "#FFFEFB");
        public Color Canvas => Choose("#1C1B19", "#F5F3EE");
        public Color ControlFill => Choose("#302E2A", "#FFFEFB");
        public Color Error => Choose("#F09D91", "#A4262C");
        public Color Foreground => Choose("#F4F4F4", "#1C1C1C");
        public Color Muted => Choose("#B1B1B1", "#646464");
        public Color Border => Choose("#554B3C", "#DCCEBA");
        public Color Header => Choose("#302B23", "#FFF4E5");
        public Color Accent => Choose("#E6B768", "#E6AE43");
        public Color BranchFill => Choose("#55412A", "#F1DCC0");
        public Color HoverFill => Choose("#39352F", "#F6EFE6");
        public Color SelectionFill => Choose("#334C64", "#DDEBFA");
        public Color ScrollThumb => Choose("#766B5C", "#CDBDA5");
    }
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
            // Retain the native large source so the grid and scaled displays do not enlarge a tiny list icon.
            SHGetFileInfo(folder ? "folder" : "sample" + key, folder ? 0x10u : 0x80u, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), 0x100 | 0x10);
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
        string marker = Path.Combine(root, ".foldertrail-seeded");
        if (File.Exists(marker)) return;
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
        WriteIfMissing(Path.Combine(root, "使用说明.txt"), "这些是 FolderTrail 专用测试文件。\r\n可测试四层展开、定向拖动、滚动、状态恢复，以及复制、移动、回收站、重命名和撤销。\r\n测试资料只在首次运行时生成；删除的测试文件不会在重启后重新出现。\r\n");
        File.WriteAllText(marker, "FolderTrail demo seeded once.\r\n");
        File.SetAttributes(marker, FileAttributes.Hidden);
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
        if (!Path.IsPathFullyQualified(path)) return false;
        string root = Path.GetFullPath(Paths.DemoRoot).TrimEnd(Path.DirectorySeparatorChar);
        string full = Path.GetFullPath(path);
        if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        return AccessPolicy.IsPlainLocalPath(full);
    }
    internal static string CreateShortcut(string? directory = null)
    {
        directory ??= Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("无法创建测试快捷方式。");
        dynamic shell = Activator.CreateInstance(type)!;
        object? shortcutObject = null;
        try
        {
            string shortcutPath;
            for (int index = 1; ; index++)
            {
                shortcutPath = Path.Combine(directory, ShortcutName + (index == 1 ? "" : $" ({index})") + ".lnk");
                if (!File.Exists(shortcutPath) && !Directory.Exists(shortcutPath)) break;
                if (!File.Exists(shortcutPath) || (File.GetAttributes(shortcutPath) & FileAttributes.ReparsePoint) != 0) continue;
                dynamic existing = shell.CreateShortcut(shortcutPath);
                try { if ((string)existing.Description == "FolderTrail 专用测试目录") break; }
                finally { Marshal.FinalReleaseComObject(existing); }
            }
            dynamic shortcut = shell.CreateShortcut(shortcutPath); shortcutObject = shortcut;
            shortcut.TargetPath = Paths.DemoRoot; shortcut.Description = "FolderTrail 专用测试目录"; shortcut.WorkingDirectory = Paths.DemoRoot; shortcut.Save();
            return shortcutPath;
        }
        finally
        {
            if (shortcutObject != null) Marshal.FinalReleaseComObject(shortcutObject);
            Marshal.FinalReleaseComObject(shell);
        }
    }
}
