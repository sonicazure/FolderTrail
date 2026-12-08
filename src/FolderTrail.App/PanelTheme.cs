using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FolderTrail;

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
    internal static Brush ExtensionChipBackground => For(nameof(ThemeColors.ExtensionChipBackground));
    internal static Brush ExtensionChipForeground => For(nameof(ThemeColors.ExtensionChipForeground));
    internal static Brush FolioFooterBackground => For(nameof(ThemeColors.FolioFooterBackground));

    internal static Brush CreateFolioSurfaceOverlayBrush()
    {
        Color top = Dark ? Color.FromArgb(14, 255, 255, 255) : Color.FromArgb(160, 255, 255, 255);
        Color bottom = Dark ? Color.FromArgb(24, 0, 0, 0) : Color.FromArgb(10, 15, 23, 42);
        var brush = new LinearGradientBrush(top, bottom, new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }

    internal static Brush CreateFolioBorderBrush(bool elevated, bool dropActive)
    {
        var surface = Resolve(Tone, Dark);
        if (dropActive)
        {
            var accent = new SolidColorBrush(surface.Accent);
            accent.Freeze();
            return accent;
        }

        Color top, mid, bot;
        if (Dark)
        {
            top = elevated ? Blend(surface.ActiveBorder, System.Windows.Media.Colors.White, 0.24) : Blend(surface.Border, System.Windows.Media.Colors.White, 0.16);
            mid = elevated ? surface.ActiveBorder : surface.Border;
            bot = elevated ? Blend(surface.ActiveBorder, System.Windows.Media.Colors.Black, 0.28) : Blend(surface.Border, System.Windows.Media.Colors.Black, 0.30);
        }
        else
        {
            top = elevated ? Blend(surface.ActiveBorder, System.Windows.Media.Colors.White, 0.25) : Blend(surface.Border, System.Windows.Media.Colors.White, 0.26);
            mid = elevated ? surface.ActiveBorder : surface.Border;
            bot = elevated ? Blend(surface.ActiveBorder, System.Windows.Media.Colors.Black, 0.10) : Blend(surface.Border, System.Windows.Media.Colors.Black, 0.08);
        }

        var gradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop(top, 0.0),
                new GradientStop(mid, 0.48),
                new GradientStop(bot, 1.0)
            }
        };
        gradient.Freeze();
        return gradient;
    }

    internal static Brush CreateFolioRimBrush()
    {
        Color rim = Dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(228, 255, 255, 255);
        var brush = new SolidColorBrush(rim);
        brush.Freeze();
        return brush;
    }

    internal static Brush CreateFolioPillBackground()
    {
        var surface = Resolve(Tone, Dark);
        Color baseColor = Dark ? Blend(surface.Header, surface.Background, 0.35) : Blend(surface.Background, System.Windows.Media.Colors.White, 0.5);
        var brush = new SolidColorBrush(Color.FromArgb(Dark ? (byte)246 : (byte)248, baseColor.R, baseColor.G, baseColor.B));
        brush.Freeze();
        return brush;
    }

    internal static Brush CreateFolioFooterBackground()
    {
        var surface = Resolve(Tone, Dark);
        Color footer = Dark ? Blend(surface.Background, surface.Canvas, 0.55) : Blend(surface.Header, surface.Background, 0.32);
        var brush = new SolidColorBrush(footer);
        brush.Freeze();
        return brush;
    }

    internal static Brush CreateExtensionChipBackground()
    {
        var surface = Resolve(Tone, Dark);
        Color chip = Color.FromArgb(Dark ? (byte)32 : (byte)22, surface.Accent.R, surface.Accent.G, surface.Accent.B);
        var brush = new SolidColorBrush(chip);
        brush.Freeze();
        return brush;
    }

    internal static Brush CreateExtensionChipForeground()
    {
        var surface = Resolve(Tone, Dark);
        Color fg = Dark ? Blend(surface.Accent, System.Windows.Media.Colors.White, 0.28) : Blend(surface.Accent, surface.Foreground, 0.30);
        var brush = new SolidColorBrush(fg);
        brush.Freeze();
        return brush;
    }

    internal static Color Blend(Color first, Color second, double ratio)
    {
        double t = Math.Clamp(ratio, 0, 1);
        return Color.FromArgb(
            (byte)Math.Round(first.A + (second.A - first.A) * t),
            (byte)Math.Round(first.R + (second.R - first.R) * t),
            (byte)Math.Round(first.G + (second.G - first.G) * t),
            (byte)Math.Round(first.B + (second.B - first.B) * t));
    }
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
        public Color ExtensionChipBackground
        {
            get
            {
                var c = Current;
                return Color.FromArgb(Palette.Dark ? (byte)32 : (byte)22, c.Accent.R, c.Accent.G, c.Accent.B);
            }
        }
        public Color ExtensionChipForeground
        {
            get
            {
                var c = Current;
                return Palette.Dark ? Blend(c.Accent, System.Windows.Media.Colors.White, 0.28) : Blend(c.Accent, c.Foreground, 0.30);
            }
        }
        public Color FolioFooterBackground
        {
            get
            {
                var c = Current;
                return Palette.Dark ? Blend(c.Background, c.Canvas, 0.55) : Blend(c.Header, c.Background, 0.32);
            }
        }
    }
}
