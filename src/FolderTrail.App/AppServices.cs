using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FolderTrail;

internal static class Paths
{
    private static readonly Channel<string> InputEvents = Channel.CreateBounded<string>(
        new BoundedChannelOptions(512) { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private static readonly Lazy<Task> InputWriter = new(() => Task.Run(WriteInputEventsAsync));

    internal static void TraceInput(string message)
    {
        _ = InputWriter.Value;
        InputEvents.Writer.TryWrite($"{DateTimeOffset.Now:O} {message}");
    }

    private static async Task WriteInputEventsAsync()
    {
        string path = Path.Combine(Data, "desktop-input.log");
        await foreach (string line in InputEvents.Reader.ReadAllAsync())
        {
            try
            {
                if (File.Exists(path) && new FileInfo(path).Length >= 512 * 1024)
                    File.Move(path, path + ".1", true);
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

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
    public int HoldMilliseconds { get; set; } = 200;
    public bool GestureTimingMigrated { get; set; } = true;
    public int AutoHideMilliseconds { get; set; } = 0;
    public int MaxPinnedPreviews { get; set; } = 5;
    public string GestureStyle { get; set; } = "OrbitalArc";
    public string GestureTone { get; set; } = "Aqua";
    public string DesktopTrigger { get; set; } = "RightDrag";
    public bool DirectionGestures { get; set; } = true;
    public bool Grid { get; set; }
    public double PanelWidth { get; set; } = 288;
    public double PanelMaxHeight { get; set; } = 440;
    public int GridColumns { get; set; } = 4;
    public string Theme { get; set; } = "System";
    public string Language { get; set; } = I18n.AutoCode;
    public bool Animations { get; set; } = true;
    public int AnimationMilliseconds { get; set; } = 190;
    public string SortBy { get; set; } = "Name";
    public bool SortDescending { get; set; }
    internal bool TestOnly { get; set; }
    public bool StartMinimized { get; set; } = true;
    public bool FirstRunCompleted { get; set; }
    public bool GlobalRecallEnabled { get; set; }
    public string GlobalRecallHotkey { get; set; } = "Alt+Space";
    public string? LastRootPath { get; set; }
    public bool ManualFoldersFirst { get; set; } = true;
    public Dictionary<string, string[]> ManualOrders { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly object SaveGate = new();
    internal static Preferences Load()
    {
        try
        {
            string path = Path.Combine(Paths.Data, "settings.json");
            bool existed = File.Exists(path);
            string? raw = existed ? File.ReadAllText(path) : null;
            var settings = raw != null ? JsonSerializer.Deserialize<Preferences>(raw, Json) ?? new() : new();
            settings.HoverMilliseconds = Math.Clamp(settings.HoverMilliseconds, 100, 2000);
            if (raw != null && !raw.Contains("\"gestureTimingMigrated\"", StringComparison.OrdinalIgnoreCase))
            {
                if (settings.HoldMilliseconds is 400 or 500)
                    settings.HoldMilliseconds = 200;
                settings.GestureTimingMigrated = true;
            }
            settings.HoldMilliseconds = Math.Clamp(settings.HoldMilliseconds, 120, 2500);
            settings.AutoHideMilliseconds = settings.AutoHideMilliseconds <= 0 ? 0 : Math.Clamp(settings.AutoHideMilliseconds, 300, 3000);
            settings.MaxPinnedPreviews = Math.Clamp(settings.MaxPinnedPreviews, 0, 10);
            if (settings.GestureStyle is not ("OrbitalArc" or "GlassDew" or "HollowHalo" or "TidalBow"))
                settings.GestureStyle = "OrbitalArc";
            if (settings.GestureTone is not ("Aqua" or "Amber" or "Mist"))
                settings.GestureTone = "Aqua";
            if (settings.DesktopTrigger is not ("RightDrag" or "Middle" or "Both"))
                settings.DesktopTrigger = "RightDrag";
            settings.PanelWidth = Math.Clamp(settings.PanelWidth, 240, 420);
            settings.PanelMaxHeight = Math.Clamp(settings.PanelMaxHeight, 240, 620);
            settings.GridColumns = 4;
            settings.AnimationMilliseconds = Math.Clamp(settings.AnimationMilliseconds, 80, 350);
            if (settings.Theme != "Light" && settings.Theme != "Dark") settings.Theme = "System";
            settings.Language = I18n.NormalizeCode(settings.Language);
            if (settings.SortBy != "Modified" && settings.SortBy != "Type" && settings.SortBy != "Size") settings.SortBy = "Name";
            if (settings.GlobalRecallHotkey != "Alt+Space" && settings.GlobalRecallHotkey != "Ctrl+Alt+Space" && settings.GlobalRecallHotkey != "Ctrl+Shift+Space")
                settings.GlobalRecallHotkey = "Alt+Space";
            settings.ManualOrders = ManualOrder.Copy(settings.ManualOrders);
            return settings;
        }
        catch (Exception error) { Paths.Log("Settings load: " + error.Message); return new(); }
    }
    internal void Save()
    {
        string json = JsonSerializer.Serialize(this, Json);
        string target = Path.Combine(Paths.Data, "settings.json");
        lock (SaveGate) Paths.WriteAtomic(target, json);
    }
    internal Task SaveSnapshotBackgroundAsync()
    {
        string json = JsonSerializer.Serialize(this, Json);
        string target = Path.Combine(Paths.Data, "settings.json");
        return Task.Run(() =>
        {
            try { lock (SaveGate) Paths.WriteAtomic(target, json); }
            catch (Exception error) { Paths.Log("Background settings save: " + error.Message); }
        });
    }
    internal Preferences Copy() { var copy = (Preferences)MemberwiseClone(); copy.ManualOrders = ManualOrder.Copy(ManualOrders); return copy; }
}

internal static class Typography
{
    internal static readonly FontFamily Ui = new("Segoe UI Variable Text, Segoe UI, Noto Sans SC, HarmonyOS Sans SC, MiSans, PingFang SC, Source Han Sans SC, Microsoft YaHei UI, Yu Gothic UI, Malgun Gothic");
    internal static readonly FontFamily BrandSerif = new("Noto Serif SC, Source Han Serif SC, STSong, SimSun, Georgia, Cambria, Microsoft YaHei UI");
    internal static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Noto Sans SC, Microsoft YaHei UI, Yu Gothic UI, Malgun Gothic");

    // Use genuine Medium (500) when available; fall back to Normal rather than forcing YaHei's heavy 700 bold.
    internal static readonly FontWeight HeadingWeight = DetectHeadingWeight();

    private static FontWeight DetectHeadingWeight()
    {
        try
        {
            foreach (string familyName in new[] { "Noto Sans SC", "HarmonyOS Sans SC", "MiSans", "PingFang SC" })
            {
                var family = new FontFamily(familyName);
                if (family.FamilyTypefaces.Any(face => face.Weight == FontWeights.Medium))
                    return FontWeights.Medium;
            }
        }
        catch { }
        return FontWeights.Normal;
    }

    internal static void Apply(DependencyObject element)
    {
        TextOptions.SetTextRenderingMode(element, TextRenderingMode.ClearType);
        RenderOptions.SetClearTypeHint(element, ClearTypeHint.Enabled);
    }
}

internal readonly record struct ToneSurfaceColors(
    Color Background,
    Color Canvas,
    Color ControlFill,
    Color Error,
    Color Foreground,
    Color Muted,
    Color Border,
    Color ActiveBorder,
    Color Header,
    Color Accent,
    Color AccentForeground,
    Color BranchFill,
    Color BranchSubtleFill,
    Color HoverFill,
    Color SelectionFill,
    Color SelectionBorder,
    Color KeyCapFill,
    Color ScrollThumb);

internal static class Palette
{
    private static string _theme = "System";
    private static string _tone = "Aqua";
    internal static string Theme { get => _theme; set { if (_theme != value) { _theme = value; Refresh(); } } }
    internal static string Tone
    {
        get => _tone;
        set
        {
            string normalized = value is "Amber" or "Mist" ? value : "Aqua";
            if (_tone != normalized) { _tone = normalized; Refresh(); }
        }
    }
    private static bool? _systemDark;
    private static readonly ThemeColors Colors = new();
    private static readonly ConcurrentDictionary<string, Brush> Brushes = new();
    internal static event Action? Changed;
    internal static bool Dark => Theme == "Dark" || (Theme != "Light" && (_systemDark ??= ReadSystemDark()));
    internal static bool SystemDark => _systemDark ??= ReadSystemDark();
    internal static void Refresh() { _systemDark = null; Colors.Notify(); Changed?.Invoke(); }
    private static bool ReadSystemDark()
    {
        try { return Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1)) == 0; } catch { return false; }
    }
    internal static bool SystemTrayDark
    {
        get
        {
            try { return Convert.ToInt32(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 1)) == 0; }
            catch { return SystemDark; }
        }
    }

    private static Color Hex(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    internal static ToneSurfaceColors Resolve(string tone, bool dark) => (tone, dark) switch
    {
        // 暖珀（Amber）：温润纸面 + 琥珀金
        ("Amber", true) => new(
            Background: Hex("#211F1C"),
            Canvas: Hex("#181614"),
            ControlFill: Hex("#2B2824"),
            Error: Hex("#F09D91"),
            Foreground: Hex("#F0ECE4"),
            Muted: Hex("#9F988D"),
            Border: Hex("#3E3830"),
            ActiveBorder: Hex("#5E5343"),
            Header: Hex("#2A2723"),
            Accent: Hex("#E2B25F"),
            AccentForeground: Hex("#241C12"),
            BranchFill: Hex("#483825"),
            BranchSubtleFill: Hex("#2B261E"),
            HoverFill: Hex("#332F29"),
            SelectionFill: Hex("#2B435B"),
            SelectionBorder: Hex("#5A8DC0"),
            KeyCapFill: Hex("#312D27"),
            ScrollThumb: Hex("#6E6559")),
        ("Amber", false) => new(
            Background: Hex("#FFFEFC"),
            Canvas: Hex("#F4F0E8"),
            ControlFill: Hex("#FFFDF9"),
            Error: Hex("#A4262C"),
            Foreground: Hex("#22201D"),
            Muted: Hex("#706A61"),
            Border: Hex("#E2D8C8"),
            ActiveBorder: Hex("#CEBEA5"),
            Header: Hex("#F8F3EB"),
            Accent: Hex("#D89C3A"),
            AccentForeground: Hex("#FFFDF8"),
            BranchFill: Hex("#F2E2C7"),
            BranchSubtleFill: Hex("#FAF5EC"),
            HoverFill: Hex("#F3EEE5"),
            SelectionFill: Hex("#E1EFFC"),
            SelectionBorder: Hex("#80B3E6"),
            KeyCapFill: Hex("#F3EDE2"),
            ScrollThumb: Hex("#C5B7A2")),

        // 素玉（Mist）：清雅玉雾 + 墨玉极简
        ("Mist", true) => new(
            Background: Hex("#1E2122"),
            Canvas: Hex("#161819"),
            ControlFill: Hex("#272B2C"),
            Error: Hex("#F09D91"),
            Foreground: Hex("#ECEFED"),
            Muted: Hex("#949E9C"),
            Border: Hex("#363C3E"),
            ActiveBorder: Hex("#545F62"),
            Header: Hex("#24282A"),
            Accent: Hex("#B6C6D2"),
            AccentForeground: Hex("#1C2022"),
            BranchFill: Hex("#323C40"),
            BranchSubtleFill: Hex("#252A2C"),
            HoverFill: Hex("#2D3335"),
            SelectionFill: Hex("#2B4052"),
            SelectionBorder: Hex("#6E94B5"),
            KeyCapFill: Hex("#2C3133"),
            ScrollThumb: Hex("#636D6F")),
        ("Mist", false) => new(
            Background: Hex("#FCFDFC"),
            Canvas: Hex("#EFF2F1"),
            ControlFill: Hex("#FAFBFB"),
            Error: Hex("#A4262C"),
            Foreground: Hex("#1F2423"),
            Muted: Hex("#66706E"),
            Border: Hex("#D8E0DE"),
            ActiveBorder: Hex("#B1BEBA"),
            Header: Hex("#F3F6F5"),
            Accent: Hex("#5B7482"),
            AccentForeground: Hex("#FFFFFF"),
            BranchFill: Hex("#DDE6E8"),
            BranchSubtleFill: Hex("#F0F4F4"),
            HoverFill: Hex("#E8EEED"),
            SelectionFill: Hex("#DCE7F2"),
            SelectionBorder: Hex("#7B9DBB"),
            KeyCapFill: Hex("#E7ECEB"),
            ScrollThumb: Hex("#B2BDBA")),

        // 冰琉（Aqua，默认）：清透冰白雪琉璃 + 深海曜石冰蓝
        (_, true) => new(
            Background: Hex("#1A2027"),
            Canvas: Hex("#12171D"),
            ControlFill: Hex("#222A33"),
            Error: Hex("#F09D91"),
            Foreground: Hex("#EAF1F7"),
            Muted: Hex("#8FA1B3"),
            Border: Hex("#2E3B49"),
            ActiveBorder: Hex("#48617A"),
            Header: Hex("#202832"),
            Accent: Hex("#66BAF0"),
            AccentForeground: Hex("#112130"),
            BranchFill: Hex("#203950"),
            BranchSubtleFill: Hex("#1D2B38"),
            HoverFill: Hex("#273340"),
            SelectionFill: Hex("#244768"),
            SelectionBorder: Hex("#5AAAE8"),
            KeyCapFill: Hex("#26303B"),
            ScrollThumb: Hex("#566C82")),
        (_, false) => new(
            Background: Hex("#FBFEFF"),
            Canvas: Hex("#EDF3F8"),
            ControlFill: Hex("#F8FCFF"),
            Error: Hex("#A4262C"),
            Foreground: Hex("#1B232C"),
            Muted: Hex("#5F6F80"),
            Border: Hex("#D2E0ED"),
            ActiveBorder: Hex("#9EC0DC"),
            Header: Hex("#F0F6FC"),
            Accent: Hex("#398ED4"),
            AccentForeground: Hex("#FFFFFF"),
            BranchFill: Hex("#D4E9FA"),
            BranchSubtleFill: Hex("#EDF6FD"),
            HoverFill: Hex("#E6F0F8"),
            SelectionFill: Hex("#C9E2FA"),
            SelectionBorder: Hex("#4A98DE"),
            KeyCapFill: Hex("#E5EEF6"),
            ScrollThumb: Hex("#A6BED3"))
    };

    internal static Brush Background => For(nameof(ThemeColors.Background));
    internal static Brush Canvas => For(nameof(ThemeColors.Canvas));
    internal static Brush ControlFill => For(nameof(ThemeColors.ControlFill));
    internal static Brush Error => For(nameof(ThemeColors.Error));
    internal static Brush Foreground => For(nameof(ThemeColors.Foreground));
    internal static Brush Muted => For(nameof(ThemeColors.Muted));
    internal static Brush Border => For(nameof(ThemeColors.Border));
    internal static Brush ActiveBorder => For(nameof(ThemeColors.ActiveBorder));
    internal static Brush Header => For(nameof(ThemeColors.Header));
    internal static Brush Accent => For(nameof(ThemeColors.Accent));
    internal static Brush AccentForeground => For(nameof(ThemeColors.AccentForeground));
    internal static Brush BranchFill => For(nameof(ThemeColors.BranchFill));
    internal static Brush BranchSubtleFill => For(nameof(ThemeColors.BranchSubtleFill));
    internal static Brush HoverFill => For(nameof(ThemeColors.HoverFill));
    internal static Brush SelectionFill => For(nameof(ThemeColors.SelectionFill));
    internal static Brush SelectionBorder => For(nameof(ThemeColors.SelectionBorder));
    internal static Brush KeyCapFill => For(nameof(ThemeColors.KeyCapFill));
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
        private static ToneSurfaceColors Current => Palette.Resolve(Palette.Tone, Palette.Dark);
        public Color Background => Current.Background;
        public Color Canvas => Current.Canvas;
        public Color ControlFill => Current.ControlFill;
        public Color Error => Current.Error;
        public Color Foreground => Current.Foreground;
        public Color Muted => Current.Muted;
        public Color Border => Current.Border;
        public Color ActiveBorder => Current.ActiveBorder;
        public Color Header => Current.Header;
        public Color Accent => Current.Accent;
        public Color AccentForeground => Current.AccentForeground;
        public Color BranchFill => Current.BranchFill;
        public Color BranchSubtleFill => Current.BranchSubtleFill;
        public Color HoverFill => Current.HoverFill;
        public Color SelectionFill => Current.SelectionFill;
        public Color SelectionBorder => Current.SelectionBorder;
        public Color KeyCapFill => Current.KeyCapFill;
        public Color ScrollThumb => Current.ScrollThumb;
    }
}

internal sealed class FileEntry : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs IconChangedArgs = new(nameof(Icon));
    private ImageSource? _icon;

    internal FileEntry(
        string fullPath,
        string name,
        bool isDirectory,
        ImageSource? icon,
        DateTime modified = default,
        long length = 0,
        string? shortcutTarget = null,
        string? shortcutError = null,
        bool isCloudPlaceholder = false,
        bool needsExactIcon = false)
    {
        FullPath = fullPath;
        Name = name;
        IsDirectory = isDirectory;
        _icon = icon;
        Modified = modified;
        Length = length;
        ShortcutTarget = shortcutTarget;
        ShortcutError = shortcutError;
        IsCloudPlaceholder = isCloudPlaceholder;
        NeedsExactIcon = needsExactIcon;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string FullPath { get; }
    public string Name { get; }
    public bool IsDirectory { get; }
    public ImageSource? Icon
    {
        get => _icon;
        internal set
        {
            if (ReferenceEquals(_icon, value)) return;
            _icon = value;
            PropertyChanged?.Invoke(this, IconChangedArgs);
        }
    }
    public DateTime Modified { get; }
    public long Length { get; }
    public string? ShortcutTarget { get; }
    public string? ShortcutError { get; }
    public bool IsCloudPlaceholder { get; }
    internal bool NeedsExactIcon { get; }
    public bool IsFolderShortcut => ShortcutTarget != null;
    public bool IsNavigableDirectory => IsDirectory || ShortcutTarget != null;
    public string NavigablePath => ShortcutTarget ?? FullPath;
    public string BadgeGlyph => IsFolderShortcut ? "↗" : IsCloudPlaceholder ? "☁" : "";
    public Visibility BadgeVisibility => IsFolderShortcut || IsCloudPlaceholder ? Visibility.Visible : Visibility.Collapsed;
    public string DisplayToolTip => ShortcutTarget != null
        ? I18n.F("panel.shortcutTooltip", Name, ShortcutTarget)
        : ShortcutError != null
            ? $"{Name}\n{ShortcutError}"
            : IsCloudPlaceholder
                ? I18n.F("panel.cloudTooltip", Name)
                : Name;
}

internal static class ShellIcons
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO { public nint Icon; public int Index; public uint Attributes; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);

    private const uint ShgfiIcon = 0x00000100u;
    private const uint ShgfiUseFileAttributes = 0x00000010u;
    private const uint ShgfiLinkOverlay = 0x00008000u;
    private const int MaxExactCacheEntries = 512;

    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, ImageSource?> ExactCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> ExactExtensions = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".ico", ".lnk", ".url", ".cur", ".ani", ".scr" };
    private static readonly Lazy<Dispatcher> StaDispatcher = new(CreateStaDispatcher, LazyThreadSafetyMode.ExecutionAndPublication);

    private static Dispatcher CreateStaDispatcher()
    {
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); })
        {
            IsBackground = true,
            Name = "FolderTrail Icons"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    internal static ImageSource? For(string path, bool folder, bool folderShortcut = false)
    {
        string key = folder ? "<folder>" : folderShortcut ? "<folder-link>" : Path.GetExtension(path).ToLowerInvariant();
        return Cache.GetOrAdd(key, _ =>
        {
            var info = new SHFILEINFO();
            uint flags = ShgfiIcon | ShgfiUseFileAttributes | (folderShortcut ? ShgfiLinkOverlay : 0u);
            uint attributes = folder || folderShortcut ? 0x10u : 0x80u;
            // Retain the native large source so the grid and scaled displays do not enlarge a tiny list icon.
            SHGetFileInfo(folder || folderShortcut ? "folder" : "sample" + key, attributes, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
            return ToFrozenBitmap(info.Icon);
        });
    }

    internal static bool NeedsExactIcon(string path, bool folder, uint attributes, bool isCloudPlaceholder)
    {
        if (isCloudPlaceholder) return false;
        if (folder)
        {
            // Windows honors custom desktop.ini folder icons only when the folder carries ReadOnly or System.
            const uint customFolderMask = (uint)(FileAttributes.ReadOnly | FileAttributes.System);
            return (attributes & customFolderMask) != 0 && File.Exists(Path.Combine(path, "desktop.ini"));
        }
        return ExactExtensions.Contains(Path.GetExtension(path));
    }

    internal static Task<T> RunOnStaAsync<T>(Func<T> action, CancellationToken token)
        => StaDispatcher.Value.InvokeAsync(action, DispatcherPriority.Background, token).Task;

    internal static async Task<ImageSource?> ForExactAsync(string path, DateTime modifiedUtc, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string key = path + "|" + modifiedUtc.Ticks;
        if (ExactCache.TryGetValue(key, out var cached)) return cached;
        return await RunOnStaAsync(() =>
        {
            if (token.IsCancellationRequested) return null;
            return ExtractExact(path, key);
        }, token);
    }

    internal static ImageSource? ForExact(string path, DateTime modifiedUtc)
    {
        string key = path + "|" + modifiedUtc.Ticks;
        if (ExactCache.TryGetValue(key, out var cached)) return cached;
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) return ExtractExact(path, key);
        return StaDispatcher.Value.Invoke(() => ExtractExact(path, key));
    }

    private static ImageSource? ExtractExact(string path, string key)
    {
        if (ExactCache.TryGetValue(key, out var cached)) return cached;
        if (ExactCache.Count >= MaxExactCacheEntries) ExactCache.Clear();
        var info = new SHFILEINFO();
        SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), ShgfiIcon);
        var image = ToFrozenBitmap(info.Icon);
        if (image != null) ExactCache[key] = image;
        return image;
    }

    private static ImageSource? ToFrozenBitmap(nint iconHandle)
    {
        if (iconHandle == 0) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(iconHandle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DestroyIcon(iconHandle); }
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
        string shortcutPath;
        for (int index = 1; ; index++)
        {
            shortcutPath = Path.Combine(directory, ShortcutName + (index == 1 ? "" : $" ({index})") + ".lnk");
            if (!File.Exists(shortcutPath) && !Directory.Exists(shortcutPath)) break;
            if (!File.Exists(shortcutPath) || (File.GetAttributes(shortcutPath) & FileAttributes.ReparsePoint) != 0) continue;
            if (ShellLinks.TryRead(shortcutPath, out var existing) && existing.Description == "FolderTrail 专用测试目录") break;
        }
        ShellLinks.Create(shortcutPath, Paths.DemoRoot, "FolderTrail 专用测试目录", Paths.DemoRoot);
        return shortcutPath;
    }
}
