using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using FolderTrail.Core;
using ExpandDirection = FolderTrail.Core.ExpandDirection;

namespace FolderTrail;

internal enum PinMode
{
    None = 0,
    Desktop = 1,
    Topmost = 2
}

internal enum GestureButton
{
    Right = 0,
    Middle = 1
}

internal sealed partial class BrowserController : IDisposable
{
    private Preferences _preferences;
    private readonly BrowserSession _session = new();
    private readonly List<PanelWindow> _windows = [];
    private readonly DispatcherTimer _timer;
    private readonly SessionDiagnostics _diagnostics = new();
    private readonly DispatcherTimer _diagnosticTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _saveRootTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1200) };
    private bool _disposed;
    private bool _desktopLayerActive;
    private long _lastOpenedAt;
    private nint _foregroundAtOpen;
    private ScreenRect? _hoverSuppression;
    private long _hoverSuppressionUntil;
    private long _leaveSince;
    private ScreenRect _rootAnchor;
    private ScreenRect _rootHitBounds;
    private PanelCandidate? _hoverCandidate;
    private PanelCandidate? _candidate
    {
        get => _hoverCandidate;
        set
        {
            if (ReferenceEquals(value, _hoverCandidate)) return;
            _hoverCandidate?.CancelRead();
            _hoverCandidate = value;
        }
    }
    private DesktopTip? _desktopTip;
    private QuickPreviewWindow? _preview;
    private PanelWindow? _previewOwner;
    private readonly List<QuickPreviewWindow> _pinnedPreviews = [];
    private (Func<ScreenPoint, bool> ContainsPoint, Action Dismiss)? _activeTrayMenu;
    private ScreenPoint _lastPointerPoint;
    private long _lastPointerMovedAt;
    private PanelWindow? _corridorParent;
    private ScreenPoint _corridorOrigin;
    private bool _hasCorridorOrigin;
    private long _suppressContextMenuUntil;
    private string? _lastRootPath;
    private readonly FileOperations _files = new(AccessPolicy.Allows);
    private bool _busy, _checking, _dragging, _editing, _recalledTopmost, _desktopHoverPaused;
    private PinMode _pinMode = PinMode.None;
    internal bool OwnDropReceived { get; private set; }
    private readonly HashSet<ContextMenu> _openMenus = [];
    private int _manualMenuDepth;
    private bool HasOpenMenus => _manualMenuDepth > 0 || _openMenus.Count > 0;
    internal bool Busy => _busy;
    internal bool Checking => _checking;
    internal bool Dragging => _dragging;
    internal bool Editing => _editing;
    internal PinMode PinMode => _pinMode;
    internal bool Pinned => _pinMode != PinMode.None;
    internal bool WantsTopmost => _pinMode == PinMode.Topmost || _recalledTopmost;
    private bool NeedsTopmostBand => WantsTopmost || _desktopLayerActive;
    internal bool ShouldPanelsBeTopmost => !_checking && NeedsTopmostBand;
    internal bool DesktopHoverPaused => _desktopHoverPaused;
    internal void SetDesktopHoverPaused(bool paused)
    {
        _desktopHoverPaused = paused;
        if (paused) _pendingDesktopPress = null;
        if (paused) DiscardStandby();
        else QueueRootWarmup();
        Report(paused ? I18n.T("status.desktopPaused") : I18n.T("status.desktopResumed"));
    }
    internal bool IsPreviewOpen => _preview is { IsVisible: true };
    internal QuickPreviewWindow? PreviewWindow => _preview;
    internal int PinnedPreviewCount => _pinnedPreviews.Count;
    internal IReadOnlyList<QuickPreviewWindow> PinnedPreviews => _pinnedPreviews;
    private bool IsRightButtonDown => _hooks.PhysicalRightDown || (!_swallowedDesktopRightDown && Native.SecondaryButtonDown);
    private bool IsMiddleButtonDown => _hooks.PhysicalMiddleDown;
    private bool IsButtonDown(GestureButton button) => button == GestureButton.Middle ? IsMiddleButtonDown : IsRightButtonDown;
    private bool DesktopRightTriggerEnabled => _preferences.DesktopTrigger is "RightDrag" or "Both";
    private bool DesktopMiddleTriggerEnabled => _preferences.DesktopTrigger is "Middle" or "Both";
    internal bool HeaderDragging => _headerDrag?.Armed == true;
    internal bool InteractionPaused => _busy || _dragging || HasOpenMenus || _editing || GestureArmed;
    internal bool GestureArmed => _hold?.Armed == true || HeaderDragging;
    internal bool ShouldSuppressContextMenu => Environment.TickCount64 < _suppressContextMenuUntil;
    internal void RegisterTrayMenu(Func<ScreenPoint, bool> containsPoint, Action dismiss) => _activeTrayMenu = (containsPoint, dismiss);
    internal void UnregisterTrayMenu(Action dismiss) { if (_activeTrayMenu is { } current && ReferenceEquals(current.Dismiss, dismiss)) _activeTrayMenu = null; }
    private bool HasOpenFilterBar() => _windows.Any(window => window.IsVisible && window.IsFilterOpen);
    private bool AnyPanelImeOrFilterActive() => _windows.Any(window => window.IsVisible && (window.IsFilterOpen || window.IsImeBusy));
    internal void BeginDrag() { _dragging = true; OwnDropReceived = false; _candidate = null; CancelNormalHold(); _headerDrag = null; }
    internal void MarkOwnDrop() => OwnDropReceived = true;
    internal void EndDrag() { _dragging = false; ResumeRefresh(); }
    internal void BeginInlineEdit() { _editing = true; _candidate = null; CancelNormalHold(); _headerDrag = null; ClosePreview(); }
    internal void EndInlineEdit() { _editing = false; ResumeRefresh(); }
    internal void DragBlocked() => Report(I18n.T("status.dragBlocked"));
    internal void MenuOpened() { _manualMenuDepth++; _candidate = null; }
    internal void MenuClosed() { _manualMenuDepth = Math.Max(0, _manualMenuDepth - 1); ResumeRefresh(); }
    internal void MenuOpened(ContextMenu menu) { _openMenus.Add(menu); _candidate = null; }
    internal void MenuClosed(ContextMenu menu) { _openMenus.Remove(menu); ResumeRefresh(); }
    internal void PruneStaleMenus()
    {
        if (_openMenus.Count > 0)
            _openMenus.RemoveWhere(menu => !menu.IsOpen);
    }
    internal void SyncTopmost()
    {
        bool topmost = ShouldPanelsBeTopmost;
        foreach (var window in _windows) window.SetTopmostMode(topmost);
        _preview?.SetTopmostMode(topmost);
    }
    private void ReleaseDesktopLayer()
    {
        if (!_desktopLayerActive) return;
        _desktopLayerActive = false;
        SyncTopmost();
    }

    private void DispatchUi(Action action)
    {
        if (_checking) { action(); return; }
        Application.Current?.Dispatcher.BeginInvoke(action);
    }
    private void ResumeRefresh()
    {
        if (InteractionPaused || _disposed) return;
        foreach (var window in _windows.ToArray()) window.ResumeRefresh();
    }
    internal bool Configure(Preferences preferences)
    {
        if (_busy || _dragging || _editing || GestureArmed) return false;
        bool layoutChanged = _preferences.Grid != preferences.Grid || _preferences.PanelWidth != preferences.PanelWidth || _preferences.PanelMaxHeight != preferences.PanelMaxHeight || _preferences.GridColumns != preferences.GridColumns;
        if (layoutChanged) Dismiss();
        else CaptureViews();
        _candidate = null; CancelNormalHold(); _headerDrag = null; _pendingDesktopPress = null;
        _preferences = preferences; AccessPolicy.Current = preferences; Palette.Theme = preferences.Theme; Palette.Tone = preferences.GestureTone;
        string previousEffectiveLanguage = I18n.EffectiveLanguage;
        I18n.SetLanguage(preferences.Language);
        bool languageChanged = !string.Equals(previousEffectiveLanguage, I18n.EffectiveLanguage, StringComparison.OrdinalIgnoreCase);
        if (layoutChanged || languageChanged)
        {
            DiscardStandby();
            QueueRootWarmup();
        }
        else _standbyRoot?.UpdatePreferences(preferences);
        foreach (var window in _windows)
        {
            window.UpdatePreferences(preferences);
            if (languageChanged) window.RefreshLocalization();
        }
        _hint?.SetSkin(preferences.GestureStyle, preferences.GestureTone);
        _hintPool?.SetSkin(preferences.GestureStyle, preferences.GestureTone);
        CheckMissingDirectories();
        Report(layoutChanged ? I18n.T("status.settingsSavedNext") : I18n.T("status.settingsSavedKept")); return true;
    }
    internal void ChangeSort(string? sortBy = null, bool? descending = null)
    {
        if (_busy || _editing || GestureArmed) return;
        var draft = _preferences.Copy();
        if (sortBy != null) draft.SortBy = sortBy;
        if (descending != null) draft.SortDescending = descending.Value;
        try { draft.Save(); _preferences.SortBy = draft.SortBy; _preferences.SortDescending = draft.SortDescending; RefreshViews(); }
        catch (Exception error) { Report(I18n.F("status.sortSaveFailed", error.Message)); }
    }
    private sealed class PanelCandidate(PanelWindow parent, FileEntry entry, ScreenRect anchor, long since)
    {
        internal PanelWindow Parent { get; } = parent;
        internal FileEntry Entry { get; } = entry;
        internal ScreenRect Anchor { get; set; } = anchor;
        internal long Since { get; set; } = since;
        private FolderPrefetch? _read;
        internal Task? Preparation { get; private set; }
        internal PanelWindow? Prepared { get; set; }
        internal bool Owns(FolderPrefetch read) => ReferenceEquals(_read, read);
        internal void StartRead(BrowserController controller)
        {
            if (_read != null || Entry.IsCloudPlaceholder || Entry.IsFolderShortcut) return;
            _read = FolderPrefetch.Start(Entry.NavigablePath, controller._preferences);
            Preparation = controller.PrepareHoverPanelAsync(this, _read);
        }
        internal FolderPrefetch? TakeRead()
        {
            var read = _read;
            _read = null;
            Preparation = null;
            return read;
        }
        internal void DiscardPanel()
        {
            var panel = Prepared;
            Prepared = null;
            panel?.ForceCloseImmediately();
        }
        internal void CancelRead()
        {
            TakeRead()?.Cancel();
            DiscardPanel();
        }
    }
    private sealed record ViewSnapshot(LevelState State, ScreenRect Bounds, ScreenRect SourceRow, ExpandDirection ActualDirection);
    internal BrowserController(Preferences preferences)
    {
        _preferences = preferences;
        _lastRootPath = preferences.LastRootPath;
        _hooks = new InputHooks(MouseInput, HandleGlobalKeyDown, () => _windows.Count > 0 || _hold != null || _headerDrag != null || _pendingDesktopPress != null);
        _watchdogLastCursor = Native.Cursor();
        _lastTickAt = Environment.TickCount64;
        _timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += Tick; _timer.Start();
        _diagnosticTimer.Tick += (_, _) =>
        {
            _diagnosticTimer.Stop();
            _diagnostics.Queue(CaptureDiagnostics());
        };
        _saveRootTimer.Tick += (_, _) => { _saveRootTimer.Stop(); if (!_disposed && !_checking && Paths.CheckBase == null) _ = _preferences.SaveSnapshotBackgroundAsync(); };
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(WarmUpHint));
    }

    internal bool HandleBackspaceAction()
    {
        if (_disposed || _busy || _dragging || _editing || HasOpenMenus || GestureArmed) return false;
        if (_session.Visibility != SessionVisibility.Visible || _windows.Count == 0) return false;
        // Strict boundary: as long as a filter bar is open (even after deleting down to 0 chars),
        // Backspace belongs exclusively to the filter box and must NEVER collapse folder levels.
        var filterOwner = _windows.LastOrDefault(window => window.IsVisible && window.IsFilterOpen);
        if (filterOwner != null)
        {
            filterOwner.BackspaceFilter();
            return true;
        }
        CollapseDeepest(true);
        return true;
    }

    private bool MatchesGlobalRecallModifiers()
        => Native.AltDown && !Native.ControlDown && !Native.ShiftDown && !Native.WinDown;

    internal PanelWindow? PanelAtPointOrFocused(ScreenPoint point)
    {
        for (int index = _windows.Count - 1; index >= 0; index--)
        {
            var window = _windows[index];
            if (window.IsVisible && window.ScreenBounds.Contains(point)) return window;
        }
        return _windows.LastOrDefault(window => window.IsVisible && (window.IsActive || window.IsKeyboardFocusWithin))
            ?? _windows.LastOrDefault(window => window.IsVisible);
    }

    private bool IsCursorInAutoHideSafeZone(ScreenPoint cursor)
        => InsidePanels(cursor)
           || (_rootAnchor.Width > 0 && _rootAnchor.Contains(cursor))
           || (_rootHitBounds.Width > 0 && _rootHitBounds.Contains(cursor));

    internal bool EvaluateAutoHideAt(ScreenPoint cursor, long now)
    {
        if (_preferences.AutoHideMilliseconds <= 0
            || Pinned
            || _session.Visibility != SessionVisibility.Visible
            || _windows.Count == 0
            || !_windows[0].HasPresentedContent
            || InteractionPaused
            || HasOpenFilterBar()
            || Native.PrimaryButtonDown
            || IsRightButtonDown
            || IsMiddleButtonDown)
        {
            _leaveSince = 0;
            return false;
        }
        if (IsCursorInAutoHideSafeZone(cursor))
        {
            _leaveSince = 0;
            return false;
        }
        if (_leaveSince == 0)
        {
            _leaveSince = now;
            return false;
        }
        if (now - _leaveSince >= _preferences.AutoHideMilliseconds)
        {
            Dismiss(suppressHoverAtRoot: false);
            return true;
        }
        return false;
    }

    private bool IsShieldedByCorridor(PanelWindow parent, ScreenPoint cursor, long now)
    {
        if (!_hasCorridorOrigin || !ReferenceEquals(_corridorParent, parent)) return false;
        if (now - _lastPointerMovedAt >= 220) return false;
        int parentIndex = _windows.IndexOf(parent);
        if (parentIndex < 0 || parentIndex + 1 >= _windows.Count) return false;
        var child = _windows[parentIndex + 1];
        if (!child.IsVisible) return false;
        double scale = Native.ScaleForPoint(cursor);
        return HoverCorridor.IsMovingTowardChild(_corridorOrigin, cursor, child.CardBounds, child.ActualDirection, 14 * scale);
    }

    internal void NoteActiveBranchHover(PanelWindow parent, ScreenPoint point)
    {
        _corridorParent = parent;
        _corridorOrigin = point;
        _hasCorridorOrigin = true;
    }

    internal void ShowItemTip(string message, ScreenPoint point)
    {
        Report(message);
        if (_checking) return;
        _desktopTip?.Close();
        var tip = new DesktopTip(message, point); _desktopTip = tip;
        tip.Closed += (_, _) => { if (ReferenceEquals(_desktopTip, tip)) _desktopTip = null; };
        tip.Show();
    }
    internal void Candidate(PanelWindow parent, FileEntry entry, ScreenRect anchor)
    {
        if (_busy || _editing || HasOpenMenus || _hold != null || _headerDrag != null) return;
        if (Native.ControlDown || Native.ShiftDown || parent.SelectedCount >= 2 || parent.IsFolderClickSuppressed(entry.FullPath))
        {
            if (_candidate?.Parent == parent) _candidate = null;
            return;
        }
        int parentIndex = _windows.IndexOf(parent);
        if (parentIndex >= 0 && parentIndex + 1 < _windows.Count)
        {
            string? active = _windows[parentIndex + 1].State.SourceEntryPath ?? _windows[parentIndex + 1].State.Path;
            if (FileOperations.Same(entry.FullPath, active) || FileOperations.Same(entry.NavigablePath, active))
            {
                NoteActiveBranchHover(parent, Native.Cursor());
                _candidate = null;
                return;
            }
        }
        if (_candidate is { } old && old.Parent == parent && ReferenceEquals(old.Entry, entry))
        {
            old.Anchor = anchor;
            return;
        }
        _candidate = new(parent, entry, anchor, Environment.TickCount64);
    }
    internal void CancelCandidate(PanelWindow parent)
    {
        if (_candidate?.Parent == parent) _candidate = null;
    }
    internal void CyclePinMode()
    {
        var next = _pinMode switch
        {
            PinMode.None => PinMode.Desktop,
            PinMode.Desktop => PinMode.Topmost,
            _ => PinMode.None
        };
        SetPinMode(next);
    }
    internal void TogglePin() => CyclePinMode();
    internal void SetPinMode(PinMode mode)
    {
        if (_pinMode == mode) return;
        _pinMode = mode;
        foreach (var window in _windows) window.SetPinnedVisual(_pinMode);
        SyncTopmost();
        Report(_pinMode switch
        {
            PinMode.Desktop => I18n.T("status.pinDesktop"),
            PinMode.Topmost => I18n.T("status.pinTopmost"),
            _ => I18n.T("status.pinOff")
        });
        SaveDiagnostics();
    }

    internal void ToggleGlobalRecall()
    {
        if (_busy || _dragging || _editing || HasOpenMenus) return;
        if (_session.Visibility == SessionVisibility.Visible && _windows.Count > 0)
        {
            TemporarilyHide();
            Report(I18n.T("status.recallHidden"));
            SaveDiagnostics();
            return;
        }

        var cursor = Native.Cursor();
        double scale = Native.ScaleForPoint(cursor);
        var anchor = new ScreenRect(cursor.X - 6 * scale, cursor.Y - 12 * scale, 12 * scale, 24 * scale);
        _recalledTopmost = true;

        if (_session.Visibility == SessionVisibility.TemporarilyHidden && _windows.Count > 0 && _session.Root != null && AccessPolicy.Allows(_session.Root) && Directory.Exists(_session.Root))
        {
            _rootAnchor = anchor;
            OpenRoot(_session.Root, anchor, _session.Levels[0].Direction, _session.Levels[0].ManualDirection, keepRecalledTopmost: true);
            SyncTopmost();
            if (_windows.Count > 0)
            {
                PlaceWindow(0, _session.Levels[0].Direction, _session.Levels[0].ManualDirection);
                var active = _windows[^1];
                if (!_checking) { active.Activate(); active.FocusForKeyboard(); }
            }
            Report(I18n.T("status.recallRestored"));
            return;
        }

        string? root = ResolveRecallRoot();
        if (root == null) { _recalledTopmost = false; Report(I18n.T("status.recallNone")); return; }
        OpenRoot(root, anchor, ExpandDirection.Right, false, keepRecalledTopmost: true);
        SyncTopmost();
        if (_windows.Count > 0 && !_checking)
        {
            _windows[0].Activate();
            _windows[0].FocusForKeyboard();
        }
        Report(I18n.F("status.recallOpened", Paths.DisplayName(root)));
    }

    private string? ResolveRecallRoot()
    {
        foreach (string? candidate in new[]
        {
            _lastRootPath,
            _preferences.LastRootPath,
            _preferences.TestOnly ? null : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Paths.DemoRoot
        })
        {
            if (!string.IsNullOrWhiteSpace(candidate) && AccessPolicy.Allows(candidate) && Directory.Exists(candidate))
                return candidate;
        }
        return null;
    }

    private void RememberRootPath(string path)
    {
        _lastRootPath = path;
        if (_checking || Paths.CheckBase != null) return;
        if (FileOperations.Same(_preferences.LastRootPath, path)) return;
        _preferences.LastRootPath = path;
        // Never write settings.json synchronously on the UI thread during gesture/open hot paths.
        _saveRootTimer.Stop();
        _saveRootTimer.Start();
    }

    private bool InsidePanels(ScreenPoint point)
        => _windows.Any(window => window.IsVisible && window.InteractiveBounds.Contains(point))
           || (_preview is { IsVisible: true } preview && preview.ScreenBounds.Contains(point))
           || _pinnedPreviews.Any(pinned => pinned.IsVisible && pinned.ScreenBounds.Contains(point));
    internal void RedirectPanel(PanelWindow panel, ExpandDirection direction)
    {
        if (_busy || _editing) return;
        int index = _windows.IndexOf(panel);
        if (index < 0 || index >= _session.Levels.Count) return;
        _session.Levels[index].Direction = direction;
        _session.Levels[index].ManualDirection = true;
        PlaceWindow(index, direction, true);
        RefreshBranchHighlights();
        var actual = panel.ActualDirection;
        Report(actual == direction
            ? I18n.F("status.directionSwitched", DirectionName(actual))
            : I18n.F("status.expandedFallback", DirectionName(actual)));
    }

    internal void CollapseDeepest(bool restoreParentFocus = true)
    {
        if (_busy || _editing || _windows.Count == 0) return;
        CollapseFrom(_windows[^1], restoreParentFocus);
    }

    internal void CollapseFrom(PanelWindow panel, bool restoreParentFocus = false)
    {
        if (_busy || _editing) return;
        int index = _windows.IndexOf(panel);
        if (index < 0) return;
        if (index == 0) { Dismiss(suppressHoverAtRoot: true); return; }
        if (_previewOwner != null && _windows.IndexOf(_previewOwner) >= index) ClosePreview();
        bool shouldFocusParent = restoreParentFocus || panel.IsActive || panel.IsKeyboardFocusWithin;
        string? priorEntry = _session.Levels[index].SourceEntryPath ?? _session.Levels[index].Path;
        _candidate = null; CancelNormalHold(); _headerDrag = null;
        _session.PruneFrom(index);
        CloseWindowsFrom(index);
        RefreshBranchHighlights();
        if (shouldFocusParent && index - 1 >= 0 && index - 1 < _windows.Count)
        {
            var parent = _windows[index - 1];
            if (!_checking) parent.Activate();
            parent.FocusEntryForKeyboard(priorEntry);
        }
        Report(I18n.F("status.collapsedLayer", index + 1, index));
        SaveDiagnostics();
    }

    private static double Distance(ScreenPoint first, ScreenPoint second)
    {
        double x = first.X - second.X;
        double y = first.Y - second.Y;
        return Math.Sqrt(x * x + y * y);
    }
    internal static string DirectionName(ExpandDirection direction) => direction switch { ExpandDirection.Left => I18n.T("status.dir.left"), ExpandDirection.Up => I18n.T("status.dir.up"), ExpandDirection.Down => I18n.T("status.dir.down"), _ => I18n.T("status.dir.right") };
    internal static string DirectionGlyph(ExpandDirection direction) => direction switch { ExpandDirection.Left => "◂", ExpandDirection.Up => "▴", ExpandDirection.Down => "▾", _ => "▸" };

    internal void OpenRoot(string path, ScreenRect anchor, ExpandDirection direction, bool manual, bool keepRecalledTopmost = false,
        FolderPrefetch? prefetched = null, ScreenRect? hitBounds = null, bool fromDesktop = false, int gestureId = 0)
    {
        if (_busy || !AccessPolicy.Allows(path) || !Directory.Exists(path))
        {
            if (gestureId != 0) Paths.TraceInput($"Gesture {gestureId}: root unavailable or busy.");
            prefetched?.Cancel(); return;
        }
        if (!keepRecalledTopmost) _recalledTopmost = false;
        // Show Desktop can stack the desktop above ordinary windows. A directly invoked
        // trail stays above the shell until the user switches to another app.
        _desktopLayerActive = fromDesktop;
        _candidate = null;
        _leaveSince = 0;
        _lastOpenedAt = Environment.TickCount64;
        RememberRootPath(path);
        var result = _session.VisitRoot(path);
        long openedAt = gestureId != 0 ? Stopwatch.GetTimestamp() : 0;
        if (gestureId != 0) Paths.TraceInput($"Gesture {gestureId}: open root ({result}).");
        if (result != RootVisit.Fresh && _windows.Count > 0) _windows[0].DesktopGestureId = gestureId;
        _rootAnchor = anchor;
        _rootHitBounds = hitBounds ?? anchor;
        if (result == RootVisit.Restored)
        {
            prefetched?.Cancel();
            CheckMissingDirectories();
            foreach (var window in _windows) { window.SetPinnedVisual(_pinMode); window.SetTopmostMode(ShouldPanelsBeTopmost); window.Reveal(); }
            if (manual && _windows.Count > 0) { _session.Levels[0].Direction = direction; _session.Levels[0].ManualDirection = true; PlaceWindow(0, direction, true); }
            RefreshBranchHighlights();
            RefreshPanelElevation(_windows.LastOrDefault());
            RefreshPanelBoundsCache();
            if (!fromDesktop && !_checking && _windows.Count > 0 && Native.IsSafeToAutoActivate()) _windows[^1].ActivateForHover();
            _foregroundAtOpen = Native.ForegroundWindow;
            Report(I18n.T("status.restoredTrail")); SaveDiagnostics(); return;
        }
        if (result == RootVisit.Unchanged)
        {
            // Self-heal if Windows (e.g. Win+D) hid/minimized panels or if any panel stalled invisible while session stayed Visible.
            bool needsRecover = _windows.Count == 0 || _windows.Any(window => !(_checking ? window.IsVisible : window.IsEffectivelyVisible));
            if (needsRecover)
            {
                CheckMissingDirectories();
                if (_windows.Count == 0 && _session.Levels.Count > 0)
                {
                    _windows.Add(CreateWindow(0, prefetched)); _windows[0].SourceRow = anchor;
                    _windows[0].DesktopGestureId = gestureId;
                    prefetched = null;
                }
                foreach (var window in _windows) { window.SetPinnedVisual(_pinMode); window.SetTopmostMode(ShouldPanelsBeTopmost); window.Reveal(); }
                if (_windows.Count > 0) PlaceWindow(0, manual ? direction : _session.Levels[0].Direction, manual || _session.Levels[0].ManualDirection);
            }
            else if (_windows.Count > 0)
            {
                _windows[0].SourceRow = anchor;
            }
            prefetched?.Cancel();
        }
        if (result == RootVisit.Fresh)
        {
            if (prefetched == null && !_checking) prefetched = FolderPrefetch.Start(path, _preferences);
            ClosePreview();
            if (_hold is not { Armed: true, Parent: null }) _ = _files.ClearAsync();
            CloseWindowsFrom(0);
            _windows.Add(CreateWindow(0, prefetched, initiallyElevated: true)); _windows[0].SourceRow = anchor;
            _windows[0].DesktopGestureId = gestureId;
        }
        if (_windows.Count > 0 && (result == RootVisit.Fresh || manual))
        {
            _session.Levels[0].Direction = direction;
            _session.Levels[0].ManualDirection = manual;
            PlaceWindow(0, direction, manual);
        }
        // Set the new HWND's bounds before the first show so it never opens under the pointer at a default position.
        if (result == RootVisit.Fresh)
        {
            long beforeShow = gestureId != 0 ? Stopwatch.GetTimestamp() : 0;
            _windows[0].Reveal();
            _rootShown = true;
            if (gestureId != 0)
                Paths.TraceInput($"Gesture {gestureId}: standby={_windows[0].FromStandby}, prepareMs={Stopwatch.GetElapsedTime(openedAt, beforeShow).TotalMilliseconds:F1}, revealMs={Stopwatch.GetElapsedTime(beforeShow).TotalMilliseconds:F1}.");
            RefreshPanelBoundsCache();
        }
        SyncTopmost();
        if (!_checking && _windows.Count > 0)
        {
            foreach (var window in _windows)
                Native.RaiseAboveNoActivate(new WindowInteropHelper(window).Handle, ShouldPanelsBeTopmost);
        }
        RefreshBranchHighlights();
        RefreshPanelElevation(_windows.LastOrDefault());
        if (!fromDesktop && !_checking && _windows.Count > 0 && Native.IsSafeToAutoActivate()) _windows[^1].ActivateForHover();
        _foregroundAtOpen = Native.ForegroundWindow;
        Report(I18n.T("status.expandedFirst")); SaveDiagnostics();
    }

    internal void OpenChild(PanelWindow parent, string path, ScreenRect anchor, ExpandDirection direction, bool manual, string? sourceEntryPath = null, FolderPrefetch? prefetched = null, PanelWindow? preparedChild = null)
    {
        if (_busy || !AccessPolicy.Allows(path) || !Directory.Exists(path)) { prefetched?.Cancel(); preparedChild?.ForceCloseImmediately(); return; }
        int parentIndex = _windows.IndexOf(parent);
        if (parentIndex < 0 || !parent.IsVisible) { prefetched?.Cancel(); preparedChild?.ForceCloseImmediately(); return; }
        _candidate = null;
        _leaveSince = 0;
        _lastOpenedAt = Environment.TickCount64;
        bool changed = _session.OpenChild(parentIndex, path, direction, manual, sourceEntryPath);
        int index = parentIndex + 1;
        if (changed)
        {
            if (prefetched == null && (!_checking || _checkingStandby)) prefetched = FolderPrefetch.Start(path, _preferences);
            if (_previewOwner != null && _windows.IndexOf(_previewOwner) >= index) ClosePreview();
            CloseWindowsFrom(index);
            _windows.Add(CreateWindow(index, prefetched, initiallyElevated: true, preparedChild)); _windows[index].SourceRow = anchor;
            PlaceWindow(index, _session.Levels[index].Direction, _session.Levels[index].ManualDirection);
            _windows[index].Reveal();
        }
        else
        {
            prefetched?.Cancel();
            preparedChild?.ForceCloseImmediately();
            bool anchorChanged = _windows[index].SourceRow != anchor;
            _windows[index].SourceRow = anchor;
            if (manual || anchorChanged) PlaceWindow(index, _session.Levels[index].Direction, _session.Levels[index].ManualDirection);
        }
        if (!_checking && index < _windows.Count)
            Native.RaiseAboveNoActivate(new WindowInteropHelper(_windows[index]).Handle, ShouldPanelsBeTopmost);
        RefreshBranchHighlights();
        RefreshPanelElevation(_windows.LastOrDefault());
        if (!_checking && !_dragging && _windows.Count > 0 && Native.IsSafeToAutoActivate()) _windows[^1].ActivateForHover();
        _foregroundAtOpen = Native.ForegroundWindow;
        Report(I18n.F("status.expandedCount", _windows.Count)); SaveDiagnostics();
    }
    internal void OpenChildForDrag(PanelWindow parent, string path, ScreenRect anchor, string? sourceEntryPath = null)
    {
        if (_busy || !_dragging || !AccessPolicy.Allows(path) || !Directory.Exists(path)) return;
        OpenChild(parent, path, anchor, ExpandDirection.Right, false, sourceEntryPath);
    }
    internal async Task OpenChildFromKeyboardAsync(PanelWindow parent, string path, ScreenRect anchor, string? sourceEntryPath = null)
    {
        var initiatingFocus = Keyboard.FocusedElement;
        OpenChild(parent, path, anchor, ExpandDirection.Right, false, sourceEntryPath);
        int index = _windows.IndexOf(parent) + 1;
        if (index < 1 || index >= _windows.Count || !FileOperations.Same(_windows[index].State.Path, path)) return;
        var child = _windows[index]; await child.Ready;
        if (_disposed || _busy || !parent.IsActive || !parent.IsKeyboardFocusWithin || !ReferenceEquals(Keyboard.FocusedElement, initiatingFocus) || index >= _windows.Count || !ReferenceEquals(_windows[index], child) || !child.IsVisible) return;
        child.Activate(); child.FocusForKeyboard();
    }

    internal void AutoFocusPanelOnHover(PanelWindow panel)
    {
        if (_checking || _busy || _dragging || _editing || HasOpenMenus || GestureArmed || !panel.IsVisible) return;
        RefreshPanelElevation(panel);
        if (!Native.IsSafeToAutoActivate()) return;
        if (!panel.IsActive || !panel.IsKeyboardFocusWithin)
        {
            panel.ActivateForHover();
        }
    }

    internal void OnPanelActivated(PanelWindow panel)
    {
        _foregroundAtOpen = Native.ForegroundWindow;
        RefreshPanelElevation(panel);
        EnsureOverlappingChildrenAbove(panel);
    }

    private void EnsureOverlappingChildrenAbove(PanelWindow parent)
    {
        if (_checking || _disposed) return;
        int parentIndex = _windows.IndexOf(parent);
        if (parentIndex < 0) return;
        var parentBounds = parent.CardBounds;
        bool topmostBand = ShouldPanelsBeTopmost;
        for (int i = parentIndex + 1; i < _windows.Count; i++)
        {
            var child = _windows[i];
            if (child.IsVisible && child.CardBounds.Intersects(parentBounds))
            {
                Native.RaiseAboveNoActivate(new WindowInteropHelper(child).Handle, topmostBand);
            }
        }
    }

    internal void RefreshPanelElevation(PanelWindow? active = null)
    {
        active ??= _windows.LastOrDefault(window => window.IsVisible);
        foreach (var window in _windows) window.SetElevated(ReferenceEquals(window, active));
    }

    private PanelWindow CreateWindow(int index, FolderPrefetch? prefetched = null, bool initiallyElevated = false, PanelWindow? preparedChild = null)
    {
        PanelWindow? window = null;
        var prepared = index == 0 && initiallyElevated && StandbyEnabled ? _standbyRoot : preparedChild;
        if (prepared != null)
        {
            if (index == 0) _standbyRoot = null;
            try
            {
                prepared.BindPreparedPanel(_session.Levels[index], prefetched);
                window = prepared;
            }
            catch (Exception error)
            {
                prepared.ForceCloseImmediately();
                Paths.Log("Panel activation: " + error.Message);
            }
        }
        window ??= new PanelWindow(this, _preferences, index, _session.Levels[index], prefetched, initiallyElevated);
        if (index == 0)
        {
            window.Closed -= RootClosed;
            window.Closed += RootClosed;
        }
        window.SetPinnedVisual(_pinMode);
        return window;
    }
    private void PlaceWindow(int index, ExpandDirection direction, bool manual)
    {
        var window = _windows[index];
        var parent = index == 0 ? _rootAnchor : _windows[index - 1].CardBounds;
        var anchorPoint = window.SourceRow.Center;
        var work = Native.WorkArea(anchorPoint);
        double scale = Native.ScaleForPoint(anchorPoint);
        var size = window.LayoutSizeFor(anchorPoint);
        var result = PanelPlacement.Place(window.SourceRow, parent, size, work, direction, manual, 7 * scale, PanelWindow.ShadowMargin * scale);
        window.Place(result.Bounds, result.Direction);
        for (int child = index + 1; child < _windows.Count; child++)
        {
            var source = _windows[child - 1].ItemBounds(_session.Levels[child].SourceEntryPath ?? _session.Levels[child].Path);
            if (source != null) _windows[child].SourceRow = source.Value;
            PlaceOnly(child, _session.Levels[child].Direction);
        }
        RefreshBranchHighlights();
        RefreshPanelBoundsCache();
        SaveDiagnostics();
    }
    private void PlaceOnly(int index, ExpandDirection direction)
    {
        var window = _windows[index];
        var anchorPoint = window.SourceRow.Center;
        double scale = Native.ScaleForPoint(anchorPoint);
        var result = PanelPlacement.Place(window.SourceRow, _windows[index - 1].CardBounds,
            window.LayoutSizeFor(anchorPoint), Native.WorkArea(anchorPoint), direction, _session.Levels[index].ManualDirection, 7 * scale, PanelWindow.ShadowMargin * scale);
        window.Place(result.Bounds, result.Direction);
    }
    internal void PanelResized(PanelWindow window)
    {
        int index = _windows.IndexOf(window);
        if (index >= 0) PlaceWindow(index, _session.Levels[index].Direction, _session.Levels[index].ManualDirection);
    }

    internal void OpenFile(string path)
    {
        if (_busy || _editing || GestureArmed || !AccessPolicy.AllowsFileOpen(path) || !File.Exists(path)) return;
        ClosePreview();
        bool hid = !Pinned;
        if (hid) TemporarilyHide();
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            Report(hid ? I18n.T("status.fileOpened") : I18n.T("status.fileOpenedPinned")); SaveDiagnostics();
        }
        catch (Exception error)
        {
            if (hid && _session.Root != null) OpenRoot(_session.Root, _rootAnchor, ExpandDirection.Right, false);
            MessageBox.Show(I18n.F("status.fileOpenFailed", error.Message), I18n.T("app.name"));
        }
    }
    private void TemporarilyHide()
    {
        ClosePreview();
        _recalledTopmost = false;
        _desktopLayerActive = false;
        _leaveSince = 0;
        CaptureViews(); _candidate = null; _hoverSuppression = _rootAnchor; _hoverSuppressionUntil = Environment.TickCount64 + 1500; _session.HideForFileOpen(); foreach (var window in _windows) window.HideForFile(); RefreshPanelBoundsCache();
    }
    internal void HideForExternalActivity() { if (!Pinned && _session.Visibility == SessionVisibility.Visible) { TemporarilyHide(); SaveDiagnostics(); } }
    internal void ShowInExplorer(string path, bool select)
    {
        if (!AccessPolicy.Allows(path) || !FileOperations.Exists(path)) return;
        ClosePreview();
        bool hid = !Pinned;
        if (hid) TemporarilyHide();
        try
        {
            string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
            Process.Start(new ProcessStartInfo(explorer, (select ? "/select," : "") + "\"" + path + "\"") { UseShellExecute = true });
            Report(hid ? I18n.T("status.explorerOpened") : I18n.T("status.explorerOpenedPinned")); SaveDiagnostics();
        }
        catch (Exception error) { if (hid && _session.Root != null) OpenRoot(_session.Root, _rootAnchor, ExpandDirection.Right, false); MessageBox.Show(error.Message, I18n.T("app.name")); }
    }

    internal void Dismiss(bool suppressHoverAtRoot = false, bool immediate = false, [System.Runtime.CompilerServices.CallerMemberName] string reason = "")
    {
        if (_busy) return;
        if (_windows.Count > 0 && _windows[0].DesktopGestureId != 0)
            Paths.TraceInput($"Gesture {_windows[0].DesktopGestureId}: dismissed ({reason}).");
        _holdFinishQueued = false;
        _hold?.Prefetch?.Cancel();
        _candidate = null; _hold = null; _headerDrag = null; _editing = false; _pinMode = PinMode.None; _recalledTopmost = false; _hasCorridorOrigin = false;
        _desktopLayerActive = false;
        _openMenus.Clear(); _manualMenuDepth = 0;
        _pendingDesktopPress = null; _leaveSince = 0;
        CloseHint(); ClosePreview();
        _session.Dismiss(); CloseWindowsFrom(0, immediate: immediate);
        RefreshPanelBoundsCache();
        _ = _files.ClearAsync();
        if (suppressHoverAtRoot && _rootAnchor.Width > 0)
        {
            _hoverSuppression = _rootAnchor;
            _hoverSuppressionUntil = Environment.TickCount64 + 1500;
        }
        else
        {
            _hoverSuppression = null;
            _hoverSuppressionUntil = 0;
        }
        Report(I18n.T("status.closedAll")); SaveDiagnostics();
    }
    private bool Escape()
    {
        // Priority order: active drag / inline rename yield -> active gesture -> Quick Preview -> active filter -> full dismiss.
        PruneStaleMenus();
        if (_busy || _dragging || HasOpenMenus || _editing) return false;
        if (Native.ModifiersDown && !GestureArmed) return false;
        if (_headerDrag != null) { CancelHeaderDrag(); return true; }
        if (_hold != null) { CancelGesture(); return true; }
        if (IsPreviewOpen) { ClosePreview(); return true; }
        if (_session.Visibility != SessionVisibility.Visible) return false;
        var filtered = PanelAtPointOrFocused(Native.Cursor()) is { HasFilter: true } hovered
            ? hovered
            : _windows.LastOrDefault(window => window.HasFilter);
        if (filtered != null) { filtered.ClearFilter(); return true; }
        Dismiss(suppressHoverAtRoot: true); return true;
    }
    private List<ViewSnapshot> CaptureViews()
    {
        foreach (var window in _windows) window.CaptureState();
        return _windows.Select(window => new ViewSnapshot(window.State.Copy(), window.ScreenBounds, window.SourceRow, window.ActualDirection)).ToList();
    }
    private void CloseWindowsFrom(int index, bool immediate = false)
    {
        for (int current = _windows.Count - 1; current >= index; current--) { _windows[current].Retire(_disposed || immediate); _windows.RemoveAt(current); }
        if ((_disposed || immediate) && index == 0 && Application.Current != null)
        {
            foreach (var fading in Application.Current.Windows.OfType<PanelWindow>().Where(window => window.IsRetiring).ToArray())
                fading.ForceCloseImmediately();
        }
        RefreshPanelBoundsCache();
    }
    private void RefreshBranchHighlights()
    {
        for (int index = 0; index < _windows.Count; index++)
        {
            bool hasChild = index + 1 < _windows.Count;
            string? branch = hasChild ? (_windows[index + 1].State.SourceEntryPath ?? _windows[index + 1].State.Path) : null;
            ExpandDirection? direction = hasChild ? _windows[index + 1].ActualDirection : null;
            _windows[index].SetActiveBranch(branch, direction);
        }
    }
    internal void CheckMissingDirectories()
    {
        if (_busy) return;
        int invalid = _windows.FindIndex(window => !AccessPolicy.Allows(window.State.Path) || !Directory.Exists(window.State.Path));
        if (invalid < 0) return;
        if (_previewOwner != null && _windows.IndexOf(_previewOwner) >= invalid) ClosePreview();
        _session.PruneFrom(invalid); CloseWindowsFrom(invalid);
        if (invalid == 0 && _hold is not { Armed: true, Parent: null }) _ = _files.ClearAsync();
        RefreshBranchHighlights();
        Report(I18n.T("status.folderChangedKept")); SaveDiagnostics();
    }
    internal void OpenFromLauncher()
    {
        if (_busy) return;
        var cursor = Native.Cursor();
        var work = Native.WorkArea(cursor);
        double scale = Native.ScaleForPoint(cursor);
        var anchor = _rootAnchor.Width > 0 ? _rootAnchor : new ScreenRect(work.X + 20 * scale, work.Y + 60 * scale, 40 * scale, 50 * scale);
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
        Report(stage == names.Length ? I18n.T("status.demoOpened") : I18n.T("status.demoChanged")); SaveDiagnostics();
    }
    private void Report(string message) => StatusChanged?.Invoke(message);
    internal async void RefreshViews() { foreach (var window in _windows.ToArray()) await window.ReloadAsync(); }
    private void SaveDiagnostics()
    {
        if (_disposed) return;
        _diagnosticTimer.Stop(); _diagnosticTimer.Start();
    }
    private object CaptureDiagnostics() => new
    {
        mode = _preferences.TestOnly ? "test-directory-only" : "desktop-local-folders",
        visibility = _session.Visibility.ToString(),
        pinned = Pinned,
        pinMode = _pinMode.ToString(),
        gesture = GestureArmed,
        layers = _windows.Select(window => new
        {
            path = window.State.Path,
            visible = window.IsVisible,
            direction = window.State.Direction.ToString(),
            bounds = window.ScreenBounds,
            source = window.SourceRow,
            scrollOffset = window.State.ScrollOffset,
            selected = window.State.SelectedPaths,
            items = window.EntryCount
        }).ToArray()
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _activeTrayMenu = null;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _timer.Stop();
        _diagnosticTimer.Stop();
        _saveRootTimer.Stop();
        _hooks.Dispose();
        _candidate = null;
        _hold?.Prefetch?.Cancel();
        _hold = null;
        _headerDrag = null;
        CloseHint();
        _hintPool?.DisposeWindow();
        _hintPool = null;
        DiscardStandby();
        ClosePreview();
        CloseAllPinnedPreviews();
        _desktopTip?.Close();
        CloseWindowsFrom(0, immediate: true);
        _session.Dismiss();
        _files.Dispose();
        _diagnostics.Complete(CaptureDiagnostics());
    }
}
