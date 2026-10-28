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
    private readonly Preferences _preferences;
    private readonly BrowserSession _session = new();
    private readonly List<PanelWindow> _windows = [];
    private readonly DispatcherTimer _timer;
    private readonly InputHooks _hooks;
    private DesktopHit? _desktopHit;
    private long _desktopSince;
    private bool _desktopTriggered, _resolving, _disposed, _rootNeedsExit;
    private ScreenRect _rootAnchor;
    private PanelCandidate? _candidate;
    private Hold? _hold;
    private DirectionHint? _hint;
    private long _lastDesktopProbe;
    private readonly FileOperations _files = new(AccessPolicy.Allows);
    private bool _busy, _checking, _dragging;
    private int _menuDepth;
    internal bool Busy => _busy;
    internal bool GestureArmed => _hold?.Armed == true;
    internal void BeginDrag() { _dragging = true; _candidate = null; CancelNormalHold(); }
    internal void EndDrag() => _dragging = false;
    internal void DragBlocked() => Report("当前仅测试专用目录；启用桌面接入后可把文件拖到桌面");
    internal void MenuOpened() { _menuDepth++; _candidate = null; }
    internal void MenuClosed() => _menuDepth = Math.Max(0, _menuDepth - 1);
    internal void CancelNormalHold() { if (_hold?.Armed != true) _hold = null; }
    internal event Action<string>? StatusChanged;

    private sealed record PanelCandidate(PanelWindow Parent, FileEntry Entry, ScreenRect Anchor, long Since);
    private sealed record ViewSnapshot(LevelState State, ScreenRect Bounds, ScreenRect SourceRow);
    private sealed class Hold
    {
        internal PanelWindow? Parent;
        internal required string Path;
        internal ScreenRect Anchor;
        internal ScreenPoint Down;
        internal ScreenPoint Last;
        internal long Since;
        internal bool Armed;
        internal ExpandDirection? Direction;
        internal List<ViewSnapshot> Before = [];
        internal SessionVisibility BeforeVisibility;
    }

    internal BrowserController(Preferences preferences)
    {
        _preferences = preferences;
        _hooks = new InputHooks(MouseInput, Escape);
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += Tick; _timer.Start();
    }

    private async void Tick(object? sender, EventArgs args)
    {
        if (_disposed || _busy || _checking || _dragging || _menuDepth > 0) return;
        try
        {
            long now = Environment.TickCount64;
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
                _desktopHit = null; _desktopTriggered = false; _desktopSince = now;
                if (!_rootAnchor.Contains(point)) _rootNeedsExit = false;
                return;
            }
            if (_rootNeedsExit && _rootAnchor.Contains(point)) return;
            _rootNeedsExit = false;
            _resolving = true; _lastDesktopProbe = now;
            DesktopHit? hit;
            try { hit = await Task.Run(() => DesktopResolver.Resolve(point)); }
            finally { _resolving = false; }
            if (_disposed || !Native.IsDesktop(Native.Cursor()) || Distance(point, Native.Cursor()) > 6 * Native.Scale) return;
            if (hit == null) { _desktopHit = null; _desktopTriggered = false; _desktopSince = now; return; }
            if (_desktopHit?.Path != hit.Path)
            {
                _desktopHit = hit; _desktopSince = now; _desktopTriggered = false;
            }
            else _desktopHit = hit;
            if (!_desktopTriggered && now - _desktopSince >= _preferences.HoverMilliseconds)
            {
                _desktopTriggered = true;
                OpenRoot(hit.Path, hit.Bounds, ExpandDirection.Right, false);
            }
        }
        catch (Exception error) { Paths.Log("Polling: " + error); Report("暂时未能展开，可使用测试窗口重试"); }
    }
    private void ArmHold(Hold hold)
    {
        hold.Armed = true; hold.Before = CaptureViews(); hold.BeforeVisibility = _session.Visibility;
        _candidate = null;
        if (hold.Parent == null) Native.EndDesktopPress(hold.Down);
        _hint = new DirectionHint(); _hint.Update(hold.Last, null); _hint.Show();
        Report("已长按：向图标四周拖动选择方向；Esc 取消"); UpdateHold(hold.Last);
    }

    internal void Candidate(PanelWindow parent, FileEntry entry, ScreenRect anchor)
    {
        if (!_busy && _menuDepth == 0 && _hold == null) _candidate = new(parent, entry, anchor, Environment.TickCount64);
    }
    internal void CancelCandidate(PanelWindow parent)
    {
        if (_candidate?.Parent == parent) _candidate = null;
    }
    internal void BeginHold(PanelWindow parent, FileEntry entry, ScreenRect anchor, ScreenPoint point)
    {
        if (!_preferences.DirectionGestures || !AccessPolicy.Allows(entry.FullPath)) return;
        _hold = new() { Parent = parent, Path = entry.FullPath, Anchor = anchor, Down = point, Last = point, Since = Environment.TickCount64 };
    }

    private bool MouseInput(int message, ScreenPoint point)
    {
        if (_disposed || _busy || _dragging) return false;
        try
        {
            if (message == 0x0201 || message == 0x0204)
            {
                if (_menuDepth == 0 && _session.Visibility == SessionVisibility.Visible && !_windows.Any(window => window.IsVisible && window.ScreenBounds.Contains(point))) Dismiss();
                if (message == 0x0201 && _preferences.DirectionGestures && _desktopHit is { } hit && hit.Bounds.Contains(point) && Native.IsDesktop(point))
                    _hold = new() { Path = hit.Path, Anchor = hit.Bounds, Down = point, Last = point, Since = Environment.TickCount64 };
            }
            else if (message == 0x0200 && _hold != null) UpdateHold(point);
            else if (message == 0x0202 && _hold is { } hold)
            {
                bool handled = hold.Armed;
                _hold = null; CloseHint(); Mouse.Capture(null);
                if (handled) { Report("定向展开已完成"); SaveDiagnostics(); }
                return handled;
            }
        }
        catch (Exception error) { Paths.Log("Input: " + error); CancelGesture(); }
        return false;
    }

    private void UpdateHold(ScreenPoint point)
    {
        if (_hold is not { } hold) return;
        hold.Last = point;
        if (!hold.Armed)
        {
            if (Distance(hold.Down, point) > 7 * Native.Scale) _hold = null;
            return;
        }
        ScreenPoint icon = hold.Parent == null ? hold.Anchor.Center : new(hold.Anchor.X + 16 * Native.Scale, hold.Anchor.Center.Y);
        var direction = DirectionGesture.Resolve(icon, hold.Down, point, 18 * Native.Scale);
        _hint?.Update(point, direction);
        if (direction == null || direction == hold.Direction) return;
        hold.Direction = direction;
        if (hold.Parent == null) OpenRoot(hold.Path, hold.Anchor, direction.Value, true);
        else OpenChild(hold.Parent, hold.Path, hold.Anchor, direction.Value, true);
        Report("定向展开：" + DirectionName(direction.Value));
    }

    private static double Distance(ScreenPoint first, ScreenPoint second) => Math.Sqrt(Math.Pow(first.X - second.X, 2) + Math.Pow(first.Y - second.Y, 2));
    internal static string DirectionName(ExpandDirection direction) => direction switch { ExpandDirection.Left => "向左", ExpandDirection.Up => "向上", ExpandDirection.Down => "向下", _ => "向右" };

    internal void OpenRoot(string path, ScreenRect anchor, ExpandDirection direction, bool manual)
    {
        if (!AccessPolicy.Allows(path) || !Directory.Exists(path)) return;
        _candidate = null;
        var result = _session.VisitRoot(path);
        _rootAnchor = anchor;
        if (result == RootVisit.Restored)
        {
            foreach (var window in _windows) window.Reveal(window.State.Direction);
            if (manual && _windows.Count > 0) { _session.Levels[0].Direction = direction; _session.Levels[0].ManualDirection = true; PlaceWindow(0, direction, true); }
            Report("已恢复此前的层级和位置"); SaveDiagnostics(); return;
        }
        if (result == RootVisit.Fresh)
        {
            _ = _files.ClearAsync();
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
        if (!AccessPolicy.Allows(path) || !Directory.Exists(path)) return;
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
        else _windows[index].SourceRow = anchor;
        if (changed || manual) PlaceWindow(index, direction, manual);
        RefreshBranchHighlights();
        Report($"已展开 {_windows.Count} 层"); SaveDiagnostics();
    }

    private PanelWindow CreateWindow(int index) => new(this, _preferences, index, _session.Levels[index]);
    private void PlaceWindow(int index, ExpandDirection direction, bool manual)
    {
        var window = _windows[index];
        var parent = index == 0 ? _rootAnchor : _windows[index - 1].CardBounds;
        var work = Native.WorkArea(window.SourceRow.Center);
        var size = window.LayoutSize;
        var result = PanelPlacement.Place(window.SourceRow, parent, size, work, direction, manual, 7 * Native.Scale, PanelWindow.ShadowMargin * Native.Scale);
        window.Place(result.Bounds);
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
        window.Place(result.Bounds);
    }
    internal void PanelResized(PanelWindow window)
    {
        int index = _windows.IndexOf(window);
        if (index >= 0) PlaceWindow(index, _session.Levels[index].Direction, _session.Levels[index].ManualDirection);
    }

    internal void OpenFile(string path)
    {
        if (!AccessPolicy.Allows(path) || !File.Exists(path)) return;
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
        CaptureViews(); _candidate = null; _session.HideForFileOpen(); foreach (var window in _windows) window.HideForFile();
    }

    internal void Dismiss()
    {
        if (_busy) return;
        _candidate = null; _hold = null; CloseHint();
        _session.Dismiss(); CloseWindowsFrom(0);
        _ = _files.ClearAsync();
        _rootNeedsExit = true;
        Report("已关闭整组；下次从第一层开始"); SaveDiagnostics();
    }
    private bool Escape()
    {
        if (_busy || _menuDepth > 0) return false;
        if (_hold != null) { CancelGesture(); return true; }
        if (_session.Visibility != SessionVisibility.Visible) return false;
        Dismiss(); return true;
    }
    private List<ViewSnapshot> CaptureViews()
    {
        foreach (var window in _windows) window.CaptureState();
        return _windows.Select(window => new ViewSnapshot(window.State.Copy(), window.ScreenBounds, window.SourceRow)).ToList();
    }
    private void CancelGesture()
    {
        var hold = _hold; _hold = null; CloseHint(); Mouse.Capture(null);
        if (hold is { Armed: true })
        {
            CloseWindowsFrom(0);
            _session.Restore(hold.Before.Select(item => item.State).ToList());
            foreach (var view in hold.Before)
            {
                var window = CreateWindow(_windows.Count); window.SourceRow = view.SourceRow;
                _windows.Add(window); window.Place(view.Bounds); window.Reveal(view.State.Direction);
                if (hold.BeforeVisibility == SessionVisibility.TemporarilyHidden) window.HideForFile();
            }
            if (hold.BeforeVisibility == SessionVisibility.TemporarilyHidden) _session.HideForFileOpen();
            RefreshBranchHighlights();
        }
        Report("已取消手势，保留此前目录面板"); SaveDiagnostics();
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
        int invalid = _windows.FindIndex(window => !Directory.Exists(window.State.Path));
        if (invalid < 0) return;
        _session.PruneFrom(invalid); CloseWindowsFrom(invalid);
        if (invalid == 0) _ = _files.ClearAsync();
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
            var anchor = parent.ItemBounds(child);
            if (anchor == null) break;
            OpenChild(parent, child, anchor.Value, directions[stage++], true);
        }
        if (_windows.Count > 0) await _windows[^1].Ready;
        Report("四层示例已展开。可移回任意上层继续浏览"); SaveDiagnostics();
    }
    private void Report(string message) => StatusChanged?.Invoke(message);
    internal async void RefreshViews() { foreach (var window in _windows.ToArray()) await window.ReloadAsync(); }
    internal string? AskName(PanelWindow owner, string title, string current)
    {
        _busy = true; _candidate = null; _hold = null;
        try { return NameDialog.Ask(owner, title, current); }
        finally { _busy = false; CheckMissingDirectories(); Application.Current.Dispatcher.BeginInvoke(new Action(RefreshViews), DispatcherPriority.Background); }
    }
    internal void SystemMenu(PanelWindow owner, string[] paths, Func<string, bool> route)
    {
        if (_busy) return;
        _busy = true; _candidate = null; _hold = null;
        try { ShellContextMenu.Show(owner, paths, route); }
        catch (Exception error) { Paths.Log("System menu: " + error); MessageBox.Show(owner, "暂时无法打开系统菜单：" + error.Message, "径览"); }
        finally { _busy = false; CheckMissingDirectories(); Application.Current.Dispatcher.BeginInvoke(new Action(RefreshViews), DispatcherPriority.Background); }
    }
    internal async Task OperateAsync(IReadOnlyList<ShellRequest> requests, PanelWindow owner)
    {
        if (_busy || requests.Count == 0) return;
        _busy = true; _candidate = null; _hold = null;
        foreach (var window in _windows) window.Topmost = false;
        try
        {
            Report("正在处理文件；较长的操作会显示 Windows 进度窗口");
            var changes = await _files.ExecuteAsync(requests, new WindowInteropHelper(owner).Handle);
            foreach (var window in _windows) window.ApplyChanges(changes);
            Report(changes.Count == 0 ? "本次没有更改文件" : $"已完成 {changes.Count} 项操作，可按 Ctrl+Z 撤销");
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
    }
    internal async Task UndoAsync(PanelWindow owner)
    {
        if (_busy) return;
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
    private void SaveDiagnostics()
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
        _disposed = true; _timer.Stop(); _hooks.Dispose(); CloseHint(); CloseWindowsFrom(0); _files.Dispose();
    }
}

internal sealed class DirectionHint : Window
{
    private readonly TextBlock _label;
    internal DirectionHint()
    {
        Width = 160; Height = 40; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowActivated = false; ShowInTaskbar = false; Topmost = true; IsHitTestVisible = false;
        _label = new TextBlock { FontSize = 14, Foreground = Palette.Foreground, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        Content = new Border { Background = Palette.Header, BorderBrush = Palette.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Child = _label };
    }
    internal void Update(ScreenPoint point, ExpandDirection? direction)
    {
        string arrow = direction switch { ExpandDirection.Right => "→", ExpandDirection.Left => "←", ExpandDirection.Down => "↓", ExpandDirection.Up => "↑", _ => "↔" };
        _label.Text = arrow + "  " + (direction == null ? "拖动选择方向" : BrowserController.DirectionName(direction.Value));
        var area = Native.WorkArea(point);
        Left = Math.Clamp(point.X / Native.Scale + 18, area.X / Native.Scale, Math.Max(area.X / Native.Scale, area.Right / Native.Scale - Width));
        Top = Math.Clamp(point.Y / Native.Scale + 20, area.Y / Native.Scale, Math.Max(area.Y / Native.Scale, area.Bottom / Native.Scale - Height));
    }
}
