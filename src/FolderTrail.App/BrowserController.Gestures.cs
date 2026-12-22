using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using FolderTrail.Core;
using ExpandDirection = FolderTrail.Core.ExpandDirection;

namespace FolderTrail;

internal sealed partial class BrowserController
{
    private bool _gestureVisualActive;
    private bool _holdFinishQueued;

    private Hold? _hold;
    private HeaderDrag? _headerDrag;
    private DirectionHint? _hint;
    private DirectionHint? _hintPool;

    private sealed class Hold
    {
        internal int DesktopGeneration;
        internal PanelWindow? Parent;
        internal required string Path;
        internal string? SourceEntryPath;
        internal string? Error;
        internal ScreenRect Anchor;
        internal ScreenRect? VisualAnchor;
        internal ScreenRect? HitBounds;
        internal GestureButton Button = GestureButton.Right;
        internal ScreenPoint Down;
        internal ScreenPoint Last;
        internal ScreenPoint? IconCenter;
        internal double Scale;
        internal FolderPrefetch? Prefetch;
        internal long Since;
        internal bool Armed;
        internal ExpandDirection? Direction;
        internal List<ViewSnapshot> Before = [];
        internal SessionVisibility BeforeVisibility;
        internal ScreenRect BeforeRootAnchor;
    }
    private sealed class HeaderDrag
    {
        internal required PanelWindow Panel;
        internal int LevelIndex;
        internal ScreenPoint Down;
        internal ScreenPoint Last;
        internal bool Armed;
        internal ExpandDirection? Direction;
        internal ExpandDirection OriginalDirection;
        internal bool OriginalManual;
        internal List<ViewSnapshot> Before = [];
    }

    internal void CancelNormalHold()
    {
        if (_hold?.Armed != true)
        {
            _holdFinishQueued = false;
            _hold?.Prefetch?.Cancel();
            _hold = null;
        }
    }
    internal event Action<string>? StatusChanged;
    internal event Action<Preferences>? PreferencesChanged;
    internal event Action<bool>? GestureActivityChanged;

    private void NotifyGestureActivity(bool active)
    {
        if (_gestureVisualActive == active) return;
        _gestureVisualActive = active;
        GestureActivityChanged?.Invoke(active);
    }

    private DirectionHint EnsureHint()
    {
        if (_hintPool == null)
        {
            _hintPool = new DirectionHint(!_checking, _preferences.GestureStyle, _preferences.GestureTone);
        }
        return _hintPool;
    }

    internal void WarmUpHint()
    {
        if (_disposed || _checking) return;
        // Split cold-start warm-up across separate idle slices so the UI thread never blocks WH_MOUSE_LL past Windows' 300ms LowLevelHooksTimeout.
        DesktopResolver.WarmUp();
        PanelStyles.WarmUp();
        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            if (_disposed || _checking) return;
            PanelWindow.WarmUpTemplates();
            Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                if (_disposed || _checking) return;
                EnsureHint().WarmUp();
                QueueRootWarmup();
            }));
        }));
    }

    private void ArmHold(Hold hold)
    {
        if (hold.Armed) return;
        if (hold.Error != null)
        {
            _hold = null;
            if (hold.Parent == null) _suppressSyntheticClickOnRelease = true;
            ShowItemTip(hold.Error, hold.Down);
            return;
        }
        hold.Armed = true; hold.Before = CaptureViews(); hold.BeforeVisibility = _session.Visibility;
        hold.BeforeRootAnchor = _rootAnchor;
        _candidate = null;
        if (hold.Parent != null) Mouse.Capture(null);
        var visualAnchor = hold.VisualAnchor ?? hold.Anchor;
        var origin = hold.IconCenter ?? hold.Down;
        NotifyGestureActivity(true);
        _hint = EnsureHint();
        _hint.BeginGesture(!_checking, _preferences.GestureStyle, _preferences.GestureTone, visualAnchor, origin, hold.Last, null, snap: false);
        PrepareGestureRoot(hold);
        if (_checking) Native.SendToBack(new WindowInteropHelper(_hint).Handle);
        Report(I18n.T("status.dragPrompt")); UpdateHold(hold.Last);
    }

    internal void BeginRightGesture(PanelWindow parent, FileEntry entry, ScreenRect anchor, ScreenPoint point, ScreenPoint? iconCenter = null)
    {
        if (_busy || _editing || !_preferences.DirectionGestures || !entry.IsNavigableDirectory || !AccessPolicy.Allows(entry.NavigablePath)) return;
        double scale = Native.ScaleForPoint(point);
        var visualCenter = iconCenter ?? point;
        double box = 44 * scale;
        var visualAnchor = new ScreenRect(visualCenter.X - box / 2, visualCenter.Y - box / 2, box, box);
        _hold?.Prefetch?.Cancel();
        var prefetch = Directory.Exists(entry.NavigablePath) ? FolderPrefetch.Start(entry.NavigablePath, _preferences) : null;
        _hold = new() { Parent = parent, Path = entry.NavigablePath, SourceEntryPath = entry.FullPath, Anchor = anchor, VisualAnchor = visualAnchor, Down = point, Last = point, IconCenter = iconCenter, Prefetch = prefetch, Since = Environment.TickCount64 };
    }
    internal void BeginHeaderDrag(PanelWindow panel, ScreenPoint downPoint)
    {
        if (_busy || _dragging || _editing || HasOpenMenus || _hold != null) return;
        int index = _windows.IndexOf(panel);
        if (index < 0) return;
        _candidate = null;
        _headerDrag = new()
        {
            Panel = panel,
            LevelIndex = index,
            Down = downPoint,
            Last = downPoint,
            OriginalDirection = _session.Levels[index].Direction,
            OriginalManual = _session.Levels[index].ManualDirection
        };
    }

    private bool FinishHold(ScreenPoint point)
    {
        _holdFinishQueued = false;
        if (_hold is not { } hold) return false;
        if (hold.Armed) UpdateHold(point);
        _hold = null; CloseHint();
        if (hold.Parent != null) Mouse.Capture(null);
        if (hold.Armed)
        {
            _suppressContextMenuUntil = Environment.TickCount64 + 260;
            if (hold.Direction is { } dir)
            {
                if (hold.Parent == null)
                {
                    if (!string.Equals(hold.Before.FirstOrDefault()?.State.Path, hold.Path, StringComparison.OrdinalIgnoreCase))
                        _ = _files.ClearAsync();
                    OpenRoot(hold.Path, hold.Anchor, dir, true, prefetched: hold.Prefetch, hitBounds: hold.HitBounds, fromDesktop: true, gestureId: hold.DesktopGeneration);
                }
                else
                {
                    OpenChild(hold.Parent, hold.Path, hold.Anchor, dir, true, hold.SourceEntryPath, prefetched: hold.Prefetch);
                }
                int index = hold.Parent == null ? 0 : _windows.IndexOf(hold.Parent) + 1;
                var actual = index >= 0 && index < _windows.Count ? _windows[index].ActualDirection : dir;
                if (hold.Parent != null && !_checking && _windows.Count > 0 && !Native.PrimaryButtonDown && !IsRightButtonDown && !IsMiddleButtonDown)
                {
                    _windows[^1].ActivateForHover();
                    _foregroundAtOpen = Native.ForegroundWindow;
                }
                Report(actual == dir
                    ? I18n.F(hold.Button == GestureButton.Middle ? "status.expandedMiddle" : "status.expanded", DirectionName(actual))
                    : I18n.F("status.expandedFallback", DirectionName(actual)));
                SaveDiagnostics();
            }
            else
            {
                hold.Prefetch?.Cancel();
                if (hold.Parent == null) _standbyRoot?.PrepareRootTitle("");
                if (hold.DesktopGeneration != 0) Paths.TraceInput($"Gesture {hold.DesktopGeneration}: released without a direction.");
                Report(I18n.T("status.dragCancelledNoDir"));
            }
        }
        else
        {
            hold.Prefetch?.Cancel();
            if (!Pinned && hold.Parent == null && _session.Visibility == SessionVisibility.Visible && !InsidePanels(point)) Dismiss();
        }
        ResumeRefresh(); return hold.Armed;
    }

    private void UpdateHold(ScreenPoint point)
    {
        if (_hold is not { } hold) return;
        hold.Last = point;
        double scale = hold.Scale > 0 ? hold.Scale : (hold.Scale = Native.ScaleForPoint(hold.Anchor.Center));
        if (!hold.Armed)
        {
            // Start animating before the gesture has moved far enough to lock a direction.
            double slideThreshold = (hold.Parent == null ? 6 : 8) * scale;
            if (Distance(hold.Down, point) >= slideThreshold)
            {
                ArmHold(hold);
            }
            return;
        }
        var visualAnchor = hold.VisualAnchor ?? hold.Anchor;
        ScreenPoint origin = hold.IconCenter ?? hold.Down;
        // Hysteresis prevents direction flicker near the desktop and panel thresholds.
        double threshold = (hold.Direction != null ? (hold.Parent == null ? 6 : 9) : (hold.Parent == null ? 9 : 14)) * scale;
        var direction = DirectionGesture.Resolve(origin, hold.Down, point, threshold);
        if (direction != hold.Direction)
        {
            hold.Direction = direction;
            Report(direction is { } dir
                ? I18n.F("status.dragPromptDir", DirectionName(dir))
                : I18n.T("status.dragPrompt"));
        }
        // Keep direction resolution synchronous for release. Render only the latest visual sample.
        _hint?.QueueVector(visualAnchor, origin, point, direction);
    }

    private void UpdateHeaderDrag(ScreenPoint point)
    {
        if (_headerDrag is not { } drag) return;
        drag.Last = point;
        if (drag.LevelIndex < 0 || drag.LevelIndex >= _windows.Count || !ReferenceEquals(_windows[drag.LevelIndex], drag.Panel))
        {
            _headerDrag = null; CloseHint(); return;
        }
        double scale = Native.ScaleForPoint(drag.Down);
        var direction = DirectionGesture.ResolveHeaderDrag(drag.Down, point, 22 * scale);
        if (!drag.Armed)
        {
            if (direction == null) return;
            drag.Armed = true;
            drag.Before = CaptureViews();
            NotifyGestureActivity(true);
            _hint = EnsureHint();
            _hint.BeginGesture(!_checking, _preferences.GestureStyle, _preferences.GestureTone, drag.Panel.HeaderBounds, drag.Down, point, direction, snap: false);
            if (_checking) Native.SendToBack(new WindowInteropHelper(_hint).Handle);
        }
        if (direction == null || direction == drag.Direction)
        {
            _hint?.QueueVector(drag.Panel.HeaderBounds, drag.Down, point, drag.Panel.ActualDirection);
            return;
        }
        drag.Direction = direction;
        RedirectPanel(drag.Panel, direction.Value);
        _hint?.QueueVector(drag.Panel.HeaderBounds, drag.Down, point, drag.Panel.ActualDirection);
    }

    private bool FinishHeaderDrag(ScreenPoint point)
    {
        if (_headerDrag is not { } drag) return false;
        if (drag.Armed) UpdateHeaderDrag(point);
        bool armed = drag.Armed;
        _headerDrag = null; CloseHint(); Mouse.Capture(null);
        if (armed)
        {
            Report(I18n.F("status.directionAdjusted", DirectionName(drag.Panel.ActualDirection)));
            SaveDiagnostics();
        }
        ResumeRefresh();
        return armed;
    }

    private void CancelHeaderDrag()
    {
        var drag = _headerDrag;
        _headerDrag = null; CloseHint(); Mouse.Capture(null);
        if (drag is { Armed: true } && drag.LevelIndex >= 0 && drag.LevelIndex < _windows.Count && ReferenceEquals(_windows[drag.LevelIndex], drag.Panel))
        {
            _session.Levels[drag.LevelIndex].Direction = drag.OriginalDirection;
            _session.Levels[drag.LevelIndex].ManualDirection = drag.OriginalManual;
            PlaceWindow(drag.LevelIndex, drag.OriginalDirection, drag.OriginalManual);
            RefreshBranchHighlights();
            Report(I18n.T("status.directionDragCancelled")); SaveDiagnostics();
        }
        ResumeRefresh();
    }

    private void CancelGesture()
    {
        _holdFinishQueued = false;
        var hold = _hold; _hold = null; hold?.Prefetch?.Cancel(); CloseHint();
        if (hold is { Parent: null, Armed: true }) _standbyRoot?.PrepareRootTitle("");
        if (hold?.Parent != null) Mouse.Capture(null);
        if (_swallowedDesktopRightDown || _swallowedDesktopMiddleDown) _suppressSyntheticClickOnRelease = true;
        if (hold is { Armed: true })
        {
            _suppressContextMenuUntil = Environment.TickCount64 + 260;
            if (hold.Parent == null) { _hoverSuppression = hold.Anchor; _hoverSuppressionUntil = Environment.TickCount64 + 1500; }
        }
        Report(I18n.T("status.gestureCancelled")); SaveDiagnostics();
        ResumeRefresh();
    }
    private void CloseHint()
    {
        // FinishHold consumes the staged rows synchronously. If the gesture was
        // cancelled instead, release the snapshot before returning to standby.
        if (_standbyRoot is { FilteredCount: > 0 } standby)
            standby.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (_hold == null && ReferenceEquals(_standbyRoot, standby)) standby.ClearStagedRows();
            }));
        _hint?.HideGesture();
        _hint = null;
        NotifyGestureActivity(false);
    }
}
