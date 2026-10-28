using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FolderTrail.Core;
using ExpandDirection = FolderTrail.Core.ExpandDirection;

namespace FolderTrail;

internal sealed partial class BrowserController : IDisposable
{
    private Preferences _preferences;
    private readonly BrowserSession _session = new();
    private readonly List<PanelWindow> _windows = [];
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _diagnosticTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly InputHooks _hooks;
    private DesktopHit? _desktopHit;
    private long _desktopSince;
    private bool _desktopTriggered, _resolving, _disposed;
    private ScreenRect? _hoverSuppression;
    private ScreenRect _rootAnchor;
    private PanelCandidate? _candidate;
    private Hold? _hold;
    private DirectionHint? _hint;
    private DesktopTip? _desktopTip;
    private long _lastDesktopProbe;
    private ScreenPoint _lastProbePoint;
    private bool _hasProbePoint;
    private readonly FileOperations _files = new(AccessPolicy.Allows);
    private bool _busy, _checking, _dragging;
    internal bool OwnDropReceived { get; private set; }
    private int _menuDepth;
    internal bool Busy => _busy;
    internal bool Checking => _checking;
    internal bool Dragging => _dragging;
    internal bool InteractionPaused => _busy || _dragging || _menuDepth > 0 || GestureArmed;
    internal bool GestureArmed => _hold?.Armed == true;
    internal void BeginDrag() { _dragging = true; OwnDropReceived = false; _candidate = null; CancelNormalHold(); }
    internal void MarkOwnDrop() => OwnDropReceived = true;
    internal void EndDrag() { _dragging = false; ResumeRefresh(); }
    internal void DragBlocked() => Report("目标目录不可用，或尚未启用桌面文件夹接入");
    internal void MenuOpened() { _menuDepth++; _candidate = null; }
    internal void MenuClosed() { _menuDepth = Math.Max(0, _menuDepth - 1); ResumeRefresh(); }
    private void ResumeRefresh()
    {
        if (InteractionPaused || _disposed) return;
        foreach (var window in _windows.ToArray()) window.ResumeRefresh();
    }
    internal bool Configure(Preferences preferences)
    {
        if (_busy || _dragging || GestureArmed) return false;
        bool layoutChanged = _preferences.Grid != preferences.Grid || _preferences.PanelWidth != preferences.PanelWidth || _preferences.PanelMaxHeight != preferences.PanelMaxHeight || _preferences.GridColumns != preferences.GridColumns;
        if (layoutChanged) Dismiss();
        else CaptureViews();
        _candidate = null; CancelNormalHold();
        _preferences = preferences; AccessPolicy.Current = preferences; Palette.Theme = preferences.Theme;
        foreach (var window in _windows) window.UpdatePreferences(preferences);
        CheckMissingDirectories();
        _desktopHit = null; _desktopTriggered = false; _hasProbePoint = false;
        Report(layoutChanged ? "设置已保存；下次展开时使用新的显示方式" : "设置已保存，当前目录位置已保留"); return true;
    }
    internal void ChangeSort(string? sortBy = null, bool? descending = null)
    {
        if (_busy || GestureArmed) return;
        var draft = _preferences.Copy();
        if (sortBy != null) draft.SortBy = sortBy;
        if (descending != null) draft.SortDescending = descending.Value;
        try { draft.Save(); _preferences.SortBy = draft.SortBy; _preferences.SortDescending = draft.SortDescending; RefreshViews(); }
        catch (Exception error) { Report("排序设置未能保存：" + error.Message); }
    }
    internal void CancelNormalHold() { if (_hold?.Armed != true) _hold = null; }
    internal event Action<string>? StatusChanged;
    internal event Action<Preferences>? PreferencesChanged;

    private sealed record PanelCandidate(PanelWindow Parent, FileEntry Entry, ScreenRect Anchor, long Since);
    private sealed record ViewSnapshot(LevelState State, ScreenRect Bounds, ScreenRect SourceRow, ExpandDirection ActualDirection);
    private sealed class Hold
    {
        internal PanelWindow? Parent;
        internal required string Path;
        internal ScreenRect Anchor;
        internal ScreenPoint Down;
        internal ScreenPoint Last;
        internal ScreenPoint? IconCenter;
        internal long Since;
        internal bool Armed;
        internal ExpandDirection? Direction;
        internal List<ViewSnapshot> Before = [];
        internal SessionVisibility BeforeVisibility;
        internal ScreenRect BeforeRootAnchor;
    }

    internal BrowserController(Preferences preferences)
    {
        _preferences = preferences;
        _hooks = new InputHooks(MouseInput, () => !_checking && Escape());
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += Tick; _timer.Start();
        _diagnosticTimer.Tick += (_, _) => { _diagnosticTimer.Stop(); WriteDiagnostics(); };
    }

    private async void Tick(object? sender, EventArgs args)
    {
        if (_disposed || _busy || _checking || _dragging || _menuDepth > 0) return;
        try
        {
            long now = Environment.TickCount64;
            var cursor = Native.Cursor();
            if (_hold != null)
            {
                if (!Native.PrimaryButtonDown) { FinishHold(cursor); return; }
                if (Native.ModifiersDown && !_hold.Armed) { CancelNormalHold(); return; }
                UpdateHold(cursor);
            }
            if (_hold is { Armed: false } hold && now - hold.Since >= _preferences.HoldMilliseconds)
            {
                ArmHold(hold);
            }
            if (_hold == null && _candidate is { } candidate && now - candidate.Since >= _preferences.HoverMilliseconds)
            {
                _candidate = null;
                if (candidate.Parent.IsVisible && candidate.Anchor.Contains(Native.Cursor()))
                    OpenChild(candidate.Parent, candidate.Entry.FullPath, candidate.Anchor, ExpandDirection.Right, false);
            }
            if (_hold != null || _resolving || now - _lastDesktopProbe < 100) return;
            var point = Native.Cursor();
            if (!Native.IsDesktop(point))
            {
                _desktopTip?.Close(); _desktopTip = null;
                _desktopHit = null; _desktopTriggered = false; _desktopSince = now;
                if (_hoverSuppression is { } suppressed && !suppressed.Contains(point)) _hoverSuppression = null;
                return;
            }
            if (_hoverSuppression is { } suppression && suppression.Contains(point)) return;
            _hoverSuppression = null;
            if (Native.PrimaryButtonDown) return;
            double stationary = _hasProbePoint ? Distance(point, _lastProbePoint) : double.MaxValue;
            if (_desktopHit is { } cached && cached.Bounds.Contains(point) && stationary < 2 * Native.Scale && now - _lastDesktopProbe < 750)
            {
                if (!_desktopTriggered && now - _desktopSince >= _preferences.HoverMilliseconds)
                {
                    TriggerDesktop(cached);
                }
                return;
            }
            if (_desktopHit == null && stationary == 0 && now - _lastDesktopProbe < 900) return;
            _resolving = true; _lastDesktopProbe = now;
            _lastProbePoint = point; _hasProbePoint = true;
            DesktopHit? hit;
            try { hit = await Task.Run(() => DesktopResolver.Resolve(point)); }
            finally { _resolving = false; }
            if (_disposed || _busy || _hold != null || Native.PrimaryButtonDown || !Native.IsDesktop(Native.Cursor()) || Distance(point, Native.Cursor()) > 6 * Native.Scale) return;
            if (_hoverSuppression is { } afterProbe && afterProbe.Contains(Native.Cursor())) return;
            if (hit == null) { _desktopHit = null; _desktopTriggered = false; _desktopSince = now; return; }
            if (_desktopHit?.Path != hit.Path || _desktopHit?.Error != hit.Error)
            {
                _desktopHit = hit; _desktopSince = now; _desktopTriggered = false;
            }
            else _desktopHit = hit;
            if (!_desktopTriggered && now - _desktopSince >= _preferences.HoverMilliseconds)
            {
                TriggerDesktop(hit);
            }
        }
        catch (Exception error) { Paths.Log("Polling: " + error); Report("暂时未能展开，可使用测试窗口重试"); }
    }
    private void TriggerDesktop(DesktopHit hit)
    {
        _desktopTriggered = true;
        if (hit.Error != null)
        {
            _desktopTip?.Close();
            var tip = new DesktopTip(hit.Error, Native.Cursor()); _desktopTip = tip;
            tip.Closed += (_, _) => { if (ReferenceEquals(_desktopTip, tip)) _desktopTip = null; };
            tip.Show(); Report(hit.Error);
        }
        else OpenRoot(hit.Path, hit.Bounds, ExpandDirection.Right, false);
    }
    private void ArmHold(Hold hold, bool endDesktopPress = true)
    {
        hold.Armed = true; hold.Before = CaptureViews(); hold.BeforeVisibility = _session.Visibility;
        hold.BeforeRootAnchor = _rootAnchor;
        _candidate = null;
        if (hold.Parent == null && endDesktopPress && !Native.EndDesktopPress(hold.Down))
        {
            hold.Armed = false; _hold = null; Report("桌面暂时没有响应，已取消此次手势"); return;
        }
        if (!ReferenceEquals(_hold, hold)) return;
        Mouse.Capture(null);
        _hint = new DirectionHint(!_checking); _hint.Update(hold.Parent?.CardBounds ?? hold.Anchor, null); _hint.Show();
        if (_checking) Native.SendToBack(new WindowInteropHelper(_hint).Handle);
        Report("已长按：向图标四周拖动选择方向；Esc 取消"); UpdateHold(hold.Last);
    }

    internal void Candidate(PanelWindow parent, FileEntry entry, ScreenRect anchor)
    {
        if (!_busy && _menuDepth == 0 && _hold == null)
        {
            long since = _candidate is { } old && old.Parent == parent && FileOperations.Same(old.Entry.FullPath, entry.FullPath) ? old.Since : Environment.TickCount64;
            _candidate = new(parent, entry, anchor, since);
        }
    }
    internal void CancelCandidate(PanelWindow parent)
    {
        if (_candidate?.Parent == parent) _candidate = null;
    }
    internal void BeginHold(PanelWindow parent, FileEntry entry, ScreenRect anchor, ScreenPoint point, ScreenPoint? iconCenter = null)
    {
        if (_busy || !_preferences.DirectionGestures || !AccessPolicy.Allows(entry.FullPath)) return;
        _hold = new() { Parent = parent, Path = entry.FullPath, Anchor = anchor, Down = point, Last = point, IconCenter = iconCenter, Since = Environment.TickCount64 };
    }

    private bool MouseInput(int message, ScreenPoint point)
    {
        if (_disposed || _busy || _checking || _dragging) return false;
        try
        {
            if (message == 0x0201 || message == 0x0204)
            {
                if (message == 0x0201 && !Native.ModifiersDown && _preferences.DirectionGestures && _desktopHit is { Error: null } hit && hit.Bounds.Contains(point) && Native.IsDesktop(point))
                {
                    _hold = new() { Path = hit.Path, Anchor = hit.Bounds, Down = point, Last = point, Since = Environment.TickCount64 };
                    return false;
                }
                // Settings and our own popups belong to the current browsing interaction.
                // Clicking another application or the desktop still closes the whole chain.
                if (_session.Visibility == SessionVisibility.Visible && !InsidePanels(point) && !Native.IsOurs(point)) Dismiss();
            }
            else if (message == 0x0200 && _hold != null) UpdateHold(point);
            else if (message == 0x0202 && _hold is { } hold)
            {
                return FinishHold(point);
            }
        }
        catch (Exception error) { Paths.Log("Input: " + error); CancelGesture(); }
        return false;
    }

    private bool InsidePanels(ScreenPoint point) => _windows.Any(window => window.IsVisible && window.ScreenBounds.Contains(point));
    private bool FinishHold(ScreenPoint point)
    {
        if (_hold is not { } hold) return false;
        if (hold.Armed) UpdateHold(point);
        _hold = null; CloseHint(); Mouse.Capture(null);
        if (hold.Armed)
        {
            if (hold.Parent == null && !string.Equals(hold.Before.FirstOrDefault()?.State.Path, _session.Root, StringComparison.OrdinalIgnoreCase)) _ = _files.ClearAsync();
            Report("定向展开已完成"); SaveDiagnostics();
        }
        else if (hold.Parent == null && _session.Visibility == SessionVisibility.Visible && !InsidePanels(point)) Dismiss();
        ResumeRefresh(); return hold.Armed;
    }

    private void UpdateHold(ScreenPoint point)
    {
        if (_hold is not { } hold) return;
        hold.Last = point;
        if (!hold.Armed)
        {
            // Desktop dragging is owned by Explorer. Stop tracking before a small ordinary drag can arm later.
            double stationaryTolerance = (hold.Parent == null ? 1 : 7) * Native.Scale;
            if (Distance(hold.Down, point) > stationaryTolerance)
            {
                _hold = null;
                if (hold.Parent == null && _session.Visibility == SessionVisibility.Visible && !InsidePanels(point)) Dismiss();
            }
            return;
        }
        ScreenPoint icon = hold.IconCenter ?? (hold.Parent == null ? hold.Down : new(hold.Anchor.X + 16 * Native.Scale, hold.Anchor.Center.Y));
        var direction = DirectionGesture.Resolve(icon, hold.Down, point, 18 * Native.Scale);
        if (direction == null) { _hint?.Update(hold.Parent?.CardBounds ?? hold.Anchor, null); return; }
        if (direction == hold.Direction)
        {
            int existing = hold.Parent == null ? 0 : _windows.IndexOf(hold.Parent) + 1;
            _hint?.Update(hold.Parent?.CardBounds ?? hold.Anchor, existing >= 0 && existing < _windows.Count ? _windows[existing].ActualDirection : direction); return;
        }
        hold.Direction = direction;
        if (hold.Parent == null) OpenRoot(hold.Path, hold.Anchor, direction.Value, true);
        else OpenChild(hold.Parent, hold.Path, hold.Anchor, direction.Value, true);
        int index = hold.Parent == null ? 0 : _windows.IndexOf(hold.Parent) + 1;
        var actual = index >= 0 && index < _windows.Count ? _windows[index].ActualDirection : direction.Value;
        _hint?.Update(hold.Parent?.CardBounds ?? hold.Anchor, actual);
        Report(actual == direction ? "定向展开：" + DirectionName(actual) : "空间不足，已" + DirectionName(actual) + "展开，保留上一级条目可见");
    }

    private static double Distance(ScreenPoint first, ScreenPoint second) => Math.Sqrt(Math.Pow(first.X - second.X, 2) + Math.Pow(first.Y - second.Y, 2));
    internal static string DirectionName(ExpandDirection direction) => direction switch { ExpandDirection.Left => "向左", ExpandDirection.Up => "向上", ExpandDirection.Down => "向下", _ => "向右" };

    internal void OpenRoot(string path, ScreenRect anchor, ExpandDirection direction, bool manual)
    {
        if (_busy || !AccessPolicy.Allows(path) || !Directory.Exists(path)) return;
        _candidate = null;
        var result = _session.VisitRoot(path);
        _rootAnchor = anchor;
        if (result == RootVisit.Restored)
        {
            CheckMissingDirectories();
            foreach (var window in _windows) window.Reveal(window.State.Direction);
            if (manual && _windows.Count > 0) { _session.Levels[0].Direction = direction; _session.Levels[0].ManualDirection = true; PlaceWindow(0, direction, true); }
            Report("已恢复此前的层级和位置"); SaveDiagnostics(); return;
        }
        if (result == RootVisit.Fresh)
        {
            if (_hold is not { Armed: true, Parent: null }) _ = _files.ClearAsync();
            CloseWindowsFrom(0);
            _windows.Add(CreateWindow(0)); _windows[0].SourceRow = anchor;
            _windows[0].Reveal(direction);
        }
        if (_windows.Count > 0 && (result == RootVisit.Fresh || manual))
        {
            _session.Levels[0].Direction = direction;
            _session.Levels[0].ManualDirection = manual;
            PlaceWindow(0, direction, manual);
        }
        Report("已展开第一层"); SaveDiagnostics();
    }

    internal void OpenChild(PanelWindow parent, string path, ScreenRect anchor, ExpandDirection direction, bool manual)
    {
        if (_busy || !AccessPolicy.Allows(path) || !Directory.Exists(path)) return;
        int parentIndex = _windows.IndexOf(parent);
        if (parentIndex < 0 || !parent.IsVisible) return;
        _candidate = null;
        bool changed = _session.OpenChild(parentIndex, path, direction, manual);
        int index = parentIndex + 1;
        if (changed)
        {
            CloseWindowsFrom(index);
            _windows.Add(CreateWindow(index)); _windows[index].SourceRow = anchor;
            _windows[index].Reveal(direction);
        }
        bool anchorChanged = _windows[index].SourceRow != anchor;
        _windows[index].SourceRow = anchor;
        if (changed || manual || anchorChanged) PlaceWindow(index, _session.Levels[index].Direction, _session.Levels[index].ManualDirection);
        RefreshBranchHighlights();
        Report($"已展开 {_windows.Count} 层"); SaveDiagnostics();
    }
    internal async Task OpenChildFromKeyboardAsync(PanelWindow parent, string path, ScreenRect anchor)
    {
        var initiatingFocus = Keyboard.FocusedElement;
        OpenChild(parent, path, anchor, ExpandDirection.Right, false);
        int index = _windows.IndexOf(parent) + 1;
        if (index < 1 || index >= _windows.Count || !FileOperations.Same(_windows[index].State.Path, path)) return;
        var child = _windows[index]; await child.Ready;
        if (_disposed || _busy || !parent.IsActive || !parent.IsKeyboardFocusWithin || !ReferenceEquals(Keyboard.FocusedElement, initiatingFocus) || index >= _windows.Count || !ReferenceEquals(_windows[index], child) || !child.IsVisible) return;
        child.Activate(); child.FocusForKeyboard();
    }

    private PanelWindow CreateWindow(int index) => new(this, _preferences, index, _session.Levels[index]);
    private void PlaceWindow(int index, ExpandDirection direction, bool manual)
    {
        var window = _windows[index];
        var parent = index == 0 ? _rootAnchor : _windows[index - 1].CardBounds;
        var work = Native.WorkArea(window.SourceRow.Center);
        var size = window.LayoutSize;
        var result = PanelPlacement.Place(window.SourceRow, parent, size, work, direction, manual, 7 * Native.Scale, PanelWindow.ShadowMargin * Native.Scale);
        window.Place(result.Bounds, result.Direction);
        // Keep the remembered direction, even when auto placement needed a fallback.
        for (int child = index + 1; child < _windows.Count; child++)
        {
            var source = _windows[child - 1].ItemBounds(_session.Levels[child].Path);
            if (source != null) _windows[child].SourceRow = source.Value;
            PlaceOnly(child, _session.Levels[child].Direction);
        }
        SaveDiagnostics();
    }
    private void PlaceOnly(int index, ExpandDirection direction)
    {
        var window = _windows[index];
        var result = PanelPlacement.Place(window.SourceRow, _windows[index - 1].CardBounds,
            window.LayoutSize, Native.WorkArea(window.SourceRow.Center), direction, _session.Levels[index].ManualDirection, 7 * Native.Scale, PanelWindow.ShadowMargin * Native.Scale);
        window.Place(result.Bounds, result.Direction);
    }
    internal void PanelResized(PanelWindow window)
    {
        int index = _windows.IndexOf(window);
        if (index >= 0) PlaceWindow(index, _session.Levels[index].Direction, _session.Levels[index].ManualDirection);
    }

    internal void OpenFile(string path)
    {
        if (_busy || GestureArmed || !AccessPolicy.Allows(path) || !File.Exists(path)) return;
        TemporarilyHide();
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Report("已打开文件；悬停测试入口可恢复整条路径"); SaveDiagnostics();
        }
        catch (Exception error)
        {
            OpenRoot(_session.Root!, _rootAnchor, ExpandDirection.Right, false);
            MessageBox.Show("文件未能打开：" + error.Message, "径览");
        }
    }
    private void TemporarilyHide()
    {
        CaptureViews(); _candidate = null; _hoverSuppression = _rootAnchor; _session.HideForFileOpen(); foreach (var window in _windows) window.HideForFile();
    }
    internal void HideForExternalActivity() { if (_session.Visibility == SessionVisibility.Visible) { TemporarilyHide(); SaveDiagnostics(); } }
    internal void ShowInExplorer(string path, bool select)
    {
        if (!AccessPolicy.Allows(path) || !FileOperations.Exists(path)) return;
        TemporarilyHide();
        try
        {
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(explorer, (select ? "/select," : "") + "\"" + path + "\"") { UseShellExecute = true });
            Report("已打开资源管理器；返回原入口可恢复目录链"); SaveDiagnostics();
        }
        catch (Exception error) { OpenRoot(_session.Root!, _rootAnchor, ExpandDirection.Right, false); MessageBox.Show(error.Message, "径览"); }
    }

    internal void Dismiss()
    {
        if (_busy) return;
        _candidate = null; _hold = null; CloseHint();
        _session.Dismiss(); CloseWindowsFrom(0);
        _ = _files.ClearAsync();
        _hoverSuppression = _rootAnchor;
        Report("已关闭整组；下次从第一层开始"); SaveDiagnostics();
    }
    private bool Escape()
    {
        // The native drag loop owns Escape while transferring files. Cancel the drag, not the directory chain.
        if (_busy || _dragging || _menuDepth > 0) return false;
        if (Native.ModifiersDown && _hold?.Armed != true) return false;
        if (_hold != null) { CancelGesture(); return true; }
        if (_session.Visibility != SessionVisibility.Visible) return false;
        Dismiss(); return true;
    }
    private List<ViewSnapshot> CaptureViews()
    {
        foreach (var window in _windows) window.CaptureState();
        return _windows.Select(window => new ViewSnapshot(window.State.Copy(), window.ScreenBounds, window.SourceRow, window.ActualDirection)).ToList();
    }
    private void CancelGesture()
    {
        var hold = _hold; _hold = null; CloseHint(); Mouse.Capture(null);
        if (hold is { Armed: true })
        {
            CloseWindowsFrom(0);
            _rootAnchor = hold.BeforeRootAnchor;
            var valid = hold.Before.TakeWhile(item => AccessPolicy.Allows(item.State.Path) && Directory.Exists(item.State.Path)).ToList();
            _session.Restore(valid.Select(item => item.State).ToList());
            foreach (var view in valid)
            {
                var window = CreateWindow(_windows.Count); window.SourceRow = view.SourceRow;
                _windows.Add(window); window.Place(view.Bounds, view.ActualDirection); window.Reveal(view.State.Direction);
                if (hold.BeforeVisibility == SessionVisibility.TemporarilyHidden) window.HideForFile();
            }
            if (hold.BeforeVisibility == SessionVisibility.TemporarilyHidden) _session.HideForFileOpen();
            if (hold.Parent == null) { _hoverSuppression = hold.Anchor; _desktopTriggered = true; }
            if (valid.Count == 0 && hold.Before.Count > 0) _ = _files.ClearAsync();
            RefreshBranchHighlights();
        }
        Report("已取消手势，保留此前目录面板"); SaveDiagnostics();
        ResumeRefresh();
    }
    private void CloseHint() { _hint?.Close(); _hint = null; }
    private void CloseWindowsFrom(int index)
    {
        for (int current = _windows.Count - 1; current >= index; current--) { _windows[current].Retire(_disposed); _windows.RemoveAt(current); }
    }
    private void RefreshBranchHighlights()
    {
        for (int index = 0; index < _windows.Count; index++) _windows[index].SetActiveBranch(index + 1 < _windows.Count ? _windows[index + 1].State.Path : null);
    }
    internal void CheckMissingDirectories()
    {
        if (_busy) return;
        int invalid = _windows.FindIndex(window => !AccessPolicy.Allows(window.State.Path) || !Directory.Exists(window.State.Path));
        if (invalid < 0) return;
        _session.PruneFrom(invalid); CloseWindowsFrom(invalid);
        if (invalid == 0 && _hold is not { Armed: true, Parent: null }) _ = _files.ClearAsync();
        RefreshBranchHighlights();
        Report("目录已发生变化，已保留仍有效的上层"); SaveDiagnostics();
    }
    internal void OpenFromLauncher()
    {
        if (_busy) return;
        var work = Native.WorkArea(Native.Cursor());
        var anchor = _rootAnchor.Width > 0 ? _rootAnchor : new ScreenRect(work.X + 20 * Native.Scale, work.Y + 60 * Native.Scale, 40 * Native.Scale, 50 * Native.Scale);
        OpenRoot(Paths.DemoRoot, anchor, ExpandDirection.Right, false);
    }
    internal async Task DemonstrateAsync()
    {
        if (_busy) return;
        Dismiss(); OpenFromLauncher();
        string[] names = ["01 项目资料", "01 研究计划", "01 第一轮材料"];
        ExpandDirection[] directions = [ExpandDirection.Right, ExpandDirection.Down, ExpandDirection.Left];
        int stage = 0;
        foreach (string name in names)
        {
            if (_windows.Count == 0) return;
            var parent = _windows[^1]; await parent.Ready;
            await Task.Delay(_preferences.AnimationMilliseconds + 160);
            if (!_windows.Contains(parent)) return;
            string child = Path.Combine(parent.State.Path, name);
            if (!Directory.Exists(child)) child = Directory.EnumerateDirectories(parent.State.Path).Where(AccessPolicy.Allows).Order(StringComparer.OrdinalIgnoreCase).FirstOrDefault() ?? child;
            parent.EnsureEntryVisible(child);
            var anchor = parent.ItemBounds(child);
            if (anchor == null) break;
            OpenChild(parent, child, anchor.Value, directions[stage++], true);
        }
        if (_windows.Count > 0) await _windows[^1].Ready;
        Report(stage == names.Length ? "四层示例已展开。可移回任意上层继续浏览" : "示例目录已发生改动，已保留现有层级，可从当前目录继续浏览"); SaveDiagnostics();
    }
    private void Report(string message) => StatusChanged?.Invoke(message);
    internal async void RefreshViews() { foreach (var window in _windows.ToArray()) await window.ReloadAsync(); }
    internal string? AskName(PanelWindow owner, string title, string current, bool fileName = false)
    {
        if (_busy || GestureArmed || !_windows.Contains(owner) || !owner.IsVisible) return null;
        owner.RememberKeyboardFocus();
        _busy = true; _candidate = null; _hold = null;
        try { return NameDialog.Ask(owner, title, current, fileName); }
        finally { _busy = false; CheckMissingDirectories(); Application.Current.Dispatcher.BeginInvoke(new Action(RefreshViews), DispatcherPriority.Background); }
    }
    internal void SystemMenu(PanelWindow owner, string[] paths, Func<string, bool> route)
    {
        if (_busy || GestureArmed || !_windows.Contains(owner) || !owner.IsVisible) return;
        _busy = true; _candidate = null; _hold = null;
        foreach (var window in _windows) window.Topmost = false;
        try { ShellContextMenu.Show(owner, paths, route); }
        catch (Exception error) { Paths.Log("System menu: " + error); MessageBox.Show(owner, "暂时无法打开系统菜单：" + error.Message, "径览"); }
        finally { _busy = false; foreach (var window in _windows) window.Topmost = true; CheckMissingDirectories(); Application.Current.Dispatcher.BeginInvoke(new Action(RefreshViews), DispatcherPriority.Background); }
    }
    internal async Task<bool> OperateAsync(IReadOnlyList<ShellRequest> requests, PanelWindow owner, ManualPlacement? placement = null)
    {
        if (_busy || GestureArmed || requests.Count == 0 || !_windows.Contains(owner) || !owner.IsVisible) return false;
        bool complete = false;
        owner.RememberKeyboardFocus();
        _busy = true; _candidate = null; _hold = null;
        foreach (var window in _windows) window.Topmost = false;
        try
        {
            Report("正在处理文件；较长的操作会显示 Windows 进度窗口");
            int undoBefore = _files.UndoCount;
            var nativeRequests = requests.Where(request => placement == null || request.Action != FileAction.Move || !FileOperations.Same(Path.GetDirectoryName(request.Source), placement.Folder)).ToArray();
            var changes = nativeRequests.Length == 0 ? new List<ShellChange>() : await _files.ExecuteAsync(nativeRequests, new WindowInteropHelper(owner).Handle);
            complete = changes.Count == nativeRequests.Length;
            foreach (var window in _windows) window.ApplyChanges(changes);
            var names = changes.Where(change => change.Actual != null && FileOperations.Same(Path.GetDirectoryName(change.Actual), placement?.Folder)).Select(change => Path.GetFileName(change.Actual!))
                .Concat(placement == null ? [] : requests.Where(request => request.Action == FileAction.Move && FileOperations.Same(Path.GetDirectoryName(request.Source), placement.Folder)).Select(request => Path.GetFileName(request.Source))).ToArray();
            bool ordered = await SaveOrderChangesAsync(changes, placement, names, _files.UndoCount > undoBefore);
            Report(ordered ? "已保存排列顺序，可按 Ctrl+Z 撤销" : changes.Count == 0 ? "本次没有更改文件" : $"已完成 {changes.Count} 项操作，可按 Ctrl+Z 撤销");
        }
        catch (OperationCanceledException) { Report("已取消，已完成的部分仍保留撤销记录"); }
        catch (Exception error) { Paths.Log("File operation: " + error); MessageBox.Show(owner, error.Message, "径览", MessageBoxButton.OK, MessageBoxImage.Information); }
        finally
        {
            _busy = false;
            foreach (var window in _windows) window.Topmost = true;
            CheckMissingDirectories();
            foreach (var window in _windows.ToArray()) await window.ReloadAsync();
            SaveDiagnostics();
        }
        return complete;
    }
    internal async Task UndoAsync(PanelWindow owner)
    {
        if (_busy || GestureArmed || !_windows.Contains(owner) || !owner.IsVisible) return;
        if (!CanUndo) { Report("这一组还没有可撤销的操作；关闭整组后，旧记录会清空"); return; }
        owner.RememberKeyboardFocus();
        _busy = true; _candidate = null; _hold = null;
        foreach (var window in _windows) window.Topmost = false;
        try
        {
            bool undone = await _files.UndoAsync(new WindowInteropHelper(owner).Handle, message => Application.Current.Dispatcher.Invoke(() => MessageBox.Show(owner, message, "撤销前确认", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes));
            foreach (var window in _windows) window.ApplyChanges(_files.LastUndone);
            Report(undone ? "已撤销上一次文件操作" : "当前没有可撤销的操作，或本次撤销已取消");
        }
        catch (OperationCanceledException) { Report("已取消撤销"); }
        catch (Exception error) { Paths.Log("Undo: " + error); MessageBox.Show(owner, error.Message, "径览", MessageBoxButton.OK, MessageBoxImage.Information); }
        finally { _busy = false; foreach (var window in _windows) window.Topmost = true; CheckMissingDirectories(); foreach (var window in _windows.ToArray()) await window.ReloadAsync(); SaveDiagnostics(); }
    }
    internal bool CanUndo => !_busy && _files.UndoCount > 0;
    private void SaveDiagnostics()
    {
        if (_disposed) return;
        _diagnosticTimer.Stop(); _diagnosticTimer.Start();
    }
    private void WriteDiagnostics()
    {
        try
        {
            Directory.CreateDirectory(Paths.Data);
            Paths.WriteAtomic(Path.Combine(Paths.Data, "session.json"), JsonSerializer.Serialize(new
            {
                mode = _preferences.TestOnly ? "test-directory-only" : "desktop-local-folders", visibility = _session.Visibility.ToString(), gesture = _hold?.Armed == true,
                layers = _windows.Select(window => new { path = window.State.Path, visible = window.IsVisible, direction = window.State.Direction.ToString(), bounds = window.ScreenBounds, source = window.SourceRow, scrollOffset = window.State.ScrollOffset, selected = window.State.SelectedPaths, items = window.EntryCount })
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error) { Paths.Log("Diagnostics: " + error.Message); }
    }
    public void Dispose()
    {
        _disposed = true; _timer.Stop(); _diagnosticTimer.Stop(); _hooks.Dispose(); CloseHint(); _desktopTip?.Close(); CloseWindowsFrom(0); _session.Dismiss(); _files.Dispose(); WriteDiagnostics();
    }
}

internal sealed class DirectionHint : Window
{
    private readonly System.Windows.Shapes.Path _arrow;
    private readonly Canvas _canvas;
    private static readonly Geometry ArrowGeometry = Geometry.Parse("M10,24 H40 L31,15 Q27,11 31,7 Q35,3 39,7 L59,27 Q64,32 59,37 L39,57 Q35,61 31,57 Q27,53 31,49 L40,40 H10 Q4,40 4,34 V30 Q4,24 10,24 Z");
    private static readonly Geometry ReadyGeometry = Geometry.Parse("M32,5 L43,16 H36 V28 H48 V21 L59,32 L48,43 V36 H36 V48 H43 L32,59 L21,48 H28 V36 H16 V43 L5,32 L16,21 V28 H28 V16 H21 Z");
    private long _updatedAt;
    private ExpandDirection? _lastDirection;
    internal DirectionHint(bool topmost = true)
    {
        Width = 76; Height = 76; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowActivated = false; ShowInTaskbar = false; Topmost = topmost; IsHitTestVisible = false;
        SourceInitialized += (_, _) => Native.MakePassiveOverlay(new WindowInteropHelper(this).Handle);
        _arrow = new System.Windows.Shapes.Path { Width = 64, Height = 64, Data = ReadyGeometry, Fill = Palette.Accent, Stroke = new SolidColorBrush(Color.FromArgb(185, 72, 44, 16)), StrokeThickness = 1.1, StrokeLineJoin = PenLineJoin.Round, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 7, ShadowDepth = 2, Opacity = 0.35 } };
        _canvas = new Canvas { Background = Brushes.Transparent };
        Canvas.SetLeft(_arrow, 6); Canvas.SetTop(_arrow, 6); _canvas.Children.Add(_arrow); Content = _canvas;
    }
    internal void Update(ScreenPoint point, ExpandDirection? direction)
    {
        long now = Environment.TickCount64;
        if (direction == _lastDirection && now - _updatedAt < 16) return;
        _lastDirection = direction; _updatedAt = now;
        _arrow.Data = direction == null ? ReadyGeometry : ArrowGeometry;
        double rotation = direction switch { ExpandDirection.Left => 180, ExpandDirection.Up => 270, ExpandDirection.Down => 90, _ => 0 };
        _arrow.RenderTransform = new RotateTransform(rotation, 32, 32);
        System.Windows.Automation.AutomationProperties.SetName(this, direction == null ? "可选择展开方向" : BrowserController.DirectionName(direction.Value));
        var rect = PointerTipPlacement.Place(point, new(Width * Native.Scale, Height * Native.Scale), Native.WorkArea(point), 12 * Native.Scale);
        Left = rect.X / Native.Scale; Top = rect.Y / Native.Scale;
    }
    internal void Update(ScreenRect anchor, ExpandDirection? direction)
    {
        double size = Width * Native.Scale, gap = 8 * Native.Scale;
        var bounds = direction switch
        {
            ExpandDirection.Left => new ScreenRect(anchor.X - size - gap, anchor.Center.Y - size / 2, size, size),
            ExpandDirection.Up => new ScreenRect(anchor.Center.X - size / 2, anchor.Y - size - gap, size, size),
            ExpandDirection.Down => new ScreenRect(anchor.Center.X - size / 2, anchor.Bottom + gap, size, size),
            _ => new ScreenRect(anchor.Right + gap, anchor.Center.Y - size / 2, size, size)
        };
        Update(anchor.Center, direction);
        var work = Native.WorkArea(anchor.Center);
        Left = Math.Clamp(bounds.X, work.X, Math.Max(work.X, work.Right - size)) / Native.Scale;
        Top = Math.Clamp(bounds.Y, work.Y, Math.Max(work.Y, work.Bottom - size)) / Native.Scale;
    }
    internal UIElement ArrowVisual => _canvas;
}
