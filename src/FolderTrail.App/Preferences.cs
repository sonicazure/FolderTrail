using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace FolderTrail;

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
    private static long _nextSave;
    private static long _lastSaved;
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
        long revision = Interlocked.Increment(ref _nextSave);
        string json = JsonSerializer.Serialize(this, Json);
        WriteSnapshot(Path.Combine(Paths.Data, "settings.json"), json, revision);
    }
    internal Task SaveSnapshotBackgroundAsync()
    {
        long revision = Interlocked.Increment(ref _nextSave);
        var snapshot = Copy();
        string target = Path.Combine(Paths.Data, "settings.json");
        return Task.Run(() =>
        {
            try { WriteSnapshot(target, JsonSerializer.Serialize(snapshot, Json), revision); }
            catch (Exception error) { Paths.Log("Background settings save: " + error.Message); }
        });
    }

    private static void WriteSnapshot(string target, string json, long revision)
    {
        lock (SaveGate)
        {
            if (revision <= _lastSaved) return;
            Paths.WriteAtomic(target, json);
            _lastSaved = revision;
        }
    }
    internal Preferences Copy() { var copy = (Preferences)MemberwiseClone(); copy.ManualOrders = ManualOrder.Copy(ManualOrders); return copy; }
}
