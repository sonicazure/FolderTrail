using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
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
    private readonly DispatcherTimer _diagnosticTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly DispatcherTimer _saveRootTimer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1200) };
    private readonly InputHooks _hooks;
    private bool _disposed;
    private bool _gestureVisualActive;
    private bool _holdFinishQueued;
    private PendingDesktopPress? _pendingDesktopPress;
    private int _desktopPressGeneration;
    private bool _swallowedDesktopRightDown;
    private long _swallowedRightSince;
    private bool _swallowedDesktopMiddleDown;
    private long _swallowedMiddleSince;
    private bool _suppressSyntheticClickOnRelease;
    private ScreenPoint _swallowedDownPoint;
    private nint _swallowedRightView;
    private long _lastOpenedAt;
    private nint _foregroundAtOpen;
    private ScreenRect? _hoverSuppression;
    private long _hoverSuppressionUntil;
    private long _leaveSince;
    private ScreenRect _rootAnchor;
    private ScreenRect _rootHitBounds;
    private ScreenRect[] _cachedPanelBounds = [];
    private ScreenPoint _watchdogLastCursor;
    private long _watchdogCursorMovedAt;
    private long _lastHookReinstallAt;
    private long _hookRetryInterval = 2000;
    private long _lastTickAt;
    private long _lastUiStallAt;
    private long _lastUiStallGapMs;
    private bool _sessionLocked;
    private bool _powerSuspended;
    private PanelCandidate? _candidate;
    private Hold? _hold;
    private HeaderDrag? _headerDrag;
    private DirectionHint? _hint;
    private DirectionHint? _hintPool;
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
    internal bool ShouldPanelsBeTopmost => !_checking && WantsTopmost;
    internal bool DesktopHoverPaused => _desktopHoverPaused;
    internal void SetDesktopHoverPaused(bool paused)
    {
        _desktopHoverPaused = paused;
        if (paused) _pendingDesktopPress = null;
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
                Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    if (_disposed || _checking) return;
                    PanelWindow.WarmUpRenderPipeline();
                }));
            }));
        }));
    }

    private sealed class PanelCandidate(PanelWindow parent, FileEntry entry, ScreenRect anchor, long since)
    {
        internal PanelWindow Parent { get; } = parent;
        internal FileEntry Entry { get; } = entry;
        internal ScreenRect Anchor { get; } = anchor;
        internal long Since { get; set; } = since;
    }
    private sealed record ViewSnapshot(LevelState State, ScreenRect Bounds, ScreenRect SourceRow, ExpandDirection ActualDirection);
    private sealed class PendingDesktopPress
    {
        internal int Generation;
        internal GestureButton Button;
        internal bool ReleasedForQuickOpen;
        internal bool ReleasedAfterDrag;
        internal ScreenPoint ReleasedPoint;
        internal double MaxDistance;
        internal ScreenPoint Down;
        internal ScreenPoint Last;
        internal long Since;
    }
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

    internal BrowserController(Preferences preferences)
    {
        _preferences = preferences;
        _lastRootPath = preferences.LastRootPath;
        _hooks = new InputHooks(MouseInput, HandleGlobalKeyDown, () => _windows.Count > 0 || _hold != null || _headerDrag != null || _pendingDesktopPress != null);
        _watchdogLastCursor = Native.Cursor();
        _lastTickAt = Environment.TickCount64;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
        _timer.Tick += Tick; _timer.Start();
        _diagnosticTimer.Tick += (_, _) => { _diagnosticTimer.Stop(); WriteDiagnostics(); };
        _saveRootTimer.Tick += (_, _) => { _saveRootTimer.Stop(); if (!_disposed && !_checking && Paths.CheckBase == null) _ = _preferences.SaveSnapshotBackgroundAsync(); };
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(WarmUpHint));
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs args)
    {
        if (_disposed || _checking) return;
        if (args.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
        {
            _sessionLocked = true;
        }
        else if (args.Reason is SessionSwitchReason.SessionUnlock or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
        {
            _sessionLocked = false;
            DispatchUi(() => ReinstallHooksProactively("session-unlock"));
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (_disposed || _checking) return;
        if (args.Mode == PowerModes.Suspend)
        {
            _powerSuspended = true;
        }
        else if (args.Mode == PowerModes.Resume)
        {
            _powerSuspended = false;
            DispatchUi(() => ReinstallHooksProactively("power-resume"));
        }
    }

    private void ReinstallHooksProactively(string reason)
    {
        if (_disposed || _checking) return;
        var cursor = Native.Cursor();
        _watchdogLastCursor = cursor;
        _watchdogCursorMovedAt = 0;
        _lastHookReinstallAt = Environment.TickCount64;
        _hookRetryInterval = 2000;
        if (_hooks.Reinstall(cursor, includeKeyboard: true))
        {
            ++_desktopPressGeneration;
            _swallowedDesktopRightDown = false;
            _swallowedDesktopMiddleDown = false;
            _suppressSyntheticClickOnRelease = false;
            _pendingDesktopPress = null;
            Paths.Log($"Watchdog reinstalled hooks (reason={reason}, count={_hooks.ReinstallCount}).");
        }
    }

    private bool HandleGlobalKeyDown(uint vk)
    {
        if (_disposed || _checking) return false;
        if (vk == 0x1B && _pendingDesktopPress is { ReleasedAfterDrag: true } pending)
        {
            Paths.TraceInput($"Gesture {pending.Generation}: cancelled by Escape during hit test.");
            _pendingDesktopPress = null;
            ++_desktopPressGeneration;
            return true;
        }

        // 0. Non-activating tray menu closes cleanly on Esc without stealing taskbar overflow focus.
        if (vk == 0x1B && _activeTrayMenu is { } trayMenu)
        {
            DispatchUi(trayMenu.Dismiss);
            return true;
        }

        // 1. Optional global recall hotkey (disabled by default, works from any fullscreen app when enabled).
        if (_preferences.GlobalRecallEnabled && vk == 0x20 && MatchesGlobalRecallModifiers())
        {
            if (!_busy && !_dragging && !_editing && !HasOpenMenus)
            {
                DispatchUi(ToggleGlobalRecall);
                return true;
            }
            return false;
        }

        // 2. Panel browsing shortcuts require foreground desktop/FolderTrail OR pointer actively inside a visible panel, never stealing typing from text inputs.
        bool pointerInsideVisiblePanel = _session.Visibility == SessionVisibility.Visible && _windows.Count > 0 && InsidePanels(Native.Cursor());
        if (!Native.CanHandleEscape() && !pointerInsideVisiblePanel) return false;
        if (Keyboard.FocusedElement is TextBoxBase) return false;

        if (vk == 0x1B)
        {
            if (_busy || _dragging || HasOpenMenus || _editing) return false;
            if (Native.ModifiersDown && !GestureArmed) return false;
            if (_headerDrag != null || _hold != null || IsPreviewOpen || _session.Visibility == SessionVisibility.Visible)
            {
                DispatchUi(() => Escape());
                return true;
            }
            return false;
        }

        if (_busy || _dragging || _editing || HasOpenMenus || GestureArmed) return false;
        if (_session.Visibility != SessionVisibility.Visible || _windows.Count == 0) return false;

        bool alt = Native.AltDown, ctrl = Native.ControlDown, shift = Native.ShiftDown, win = Native.WinDown;

        // Universal Backspace: always collapse the deepest level UNLESS any panel filter box is open or IME is active.
        if (vk == 0x08 && !alt && !ctrl && !shift && !win)
        {
            if (Native.IsImeComposing() || AnyPanelImeOrFilterActive()) return false;
            var focused = _windows.LastOrDefault(window => window.IsVisible && window.IsActive && window.IsKeyboardFocusWithin);
            if (focused != null) return false;
            DispatchUi(() => HandleBackspaceAction());
            return true;
        }

        // Hover-aware Space: strictly isolated from open filter boxes and active Chinese TSF IME sessions.
        if (vk == 0x20 && !alt && !ctrl && !shift && !win)
        {
            if (Native.IsImeComposing() || AnyPanelImeOrFilterActive()) return false;
            if (IsPreviewOpen)
            {
                DispatchUi(ClosePreview);
                return true;
            }
            var cursor = Native.Cursor();
            var target = PanelAtPointOrFocused(cursor);
            if (target != null && target.IsActive && target.IsKeyboardFocusWithin) return false;
            if (target == null || target.IsFilterOpen || target.IsImeBusy) return false;
            bool hasHit = target.EntryAtCursor(cursor) != null || target.SelectedEntry != null
                || (_windows.Count > 0 && _rootAnchor.Contains(cursor));
            if (!hasHit) return false;
            DispatchUi(() => TogglePreviewFor(target, null, cursor));
            return true;
        }

        // Hover-aware Alt + Arrow: immediately redirect the hovered (or focused) panel without clicking first.
        if (alt && !ctrl && !shift && !win && vk is 0x25 or 0x26 or 0x27 or 0x28)
        {
            var target = PanelAtPointOrFocused(Native.Cursor());
            if (target == null) return false;
            var direction = vk switch
            {
                0x25 => ExpandDirection.Left,
                0x26 => ExpandDirection.Up,
                0x27 => ExpandDirection.Right,
                _ => ExpandDirection.Down
            };
            DispatchUi(() => RedirectPanel(target, direction));
            return true;
        }

        // Ctrl + P: toggle Pin mode.
        if (vk == 0x50 && ctrl && !alt && !shift && !win)
        {
            DispatchUi(TogglePin);
            return true;
        }

        return false;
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

    private void RefreshPanelBoundsCache()
    {
        int capacity = _windows.Count + (_preview is { IsVisible: true } ? 1 : 0) + _pinnedPreviews.Count;
        if (capacity == 0)
        {
            _cachedPanelBounds = [];
            return;
        }
        var list = new List<ScreenRect>(capacity);
        foreach (var window in _windows)
        {
            if (window.IsVisible) list.Add(window.InteractiveBounds);
        }
        if (_preview is { IsVisible: true } preview) list.Add(preview.ScreenBounds);
        foreach (var pinned in _pinnedPreviews)
        {
            if (pinned.IsVisible) list.Add(pinned.ScreenBounds);
        }
        _cachedPanelBounds = list.Count == 0 ? [] : list.ToArray();
    }

    private bool InsidePanelsFast(ScreenPoint point)
    {
        var snapshot = _cachedPanelBounds;
        for (int i = 0; i < snapshot.Length; i++)
        {
            if (snapshot[i].Contains(point)) return true;
        }
        return false;
    }

    private static bool CanRefreshMouseHook()
        => !Native.PrimaryButtonDown && !Native.SecondaryButtonDown && !Native.MiddleButtonDown && !Native.IsForegroundElevated();

    private void CheckHookHealth(ScreenPoint cursor, long now, Func<bool> canRefresh)
    {
        if (_disposed || _sessionLocked || _powerSuspended) return;
        if (Distance(_watchdogLastCursor, cursor) >= 3)
        {
            _watchdogLastCursor = cursor;
            _watchdogCursorMovedAt = now;
        }
        if (!_hooks.AwaitingMouseCallback) _hookRetryInterval = 2000;
        if (now - _lastHookReinstallAt < _hookRetryInterval) return;
        long silentMs = now - _hooks.LastMouseEventTick;
        // Refresh once during prolonged quiet, before a stationary first click can be lost.
        bool idleRefresh = silentMs >= 60000 && !_hooks.AwaitingMouseCallback;
        bool missedMovement = _watchdogCursorMovedAt != 0 && now - _watchdogCursorMovedAt <= 2500
            && silentMs >= 600 && Distance(_hooks.LastHookPoint, cursor) >= 8;
        if (!idleRefresh && !missedMovement) return;
        if (_busy || _dragging || _hold != null || _headerDrag != null || _pendingDesktopPress != null
            || _swallowedDesktopRightDown || _swallowedDesktopMiddleDown) return;
        _lastHookReinstallAt = now;
        if (!canRefresh()) return;
        _watchdogCursorMovedAt = 0;
        _watchdogLastCursor = cursor;
        if (_hooks.AwaitingMouseCallback)
            _hookRetryInterval = Math.Min(30000, 2 * _hookRetryInterval);
        if (_hooks.Reinstall(cursor, includeKeyboard: false))
        {
            long recentStallMs = now - _lastUiStallAt <= 15000 ? _lastUiStallGapMs : 0;
            Paths.TraceInput($"Mouse hook {_hooks.ReinstallCount} registered; reason={(missedMovement ? "unreported-movement" : "idle")}, silentMs={silentMs}, recentUiStallMs={recentStallMs}; awaiting input.");
        }
    }

    private void HandBackSwallowedRightPress(ScreenPoint downPoint, int generation, string reason)
    {
        if (!_swallowedDesktopRightDown || generation != _desktopPressGeneration) return;
        if (!Pinned && _session.Visibility == SessionVisibility.Visible && !InsidePanels(downPoint) && !Native.IsOurs(downPoint))
            Dismiss(suppressHoverAtRoot: false, immediate: true);
        _swallowedDesktopRightDown = false;
        if (!_hooks.PhysicalRightDown || Native.DesktopListViewAt(Native.Cursor()) != _swallowedRightView) return;
        Paths.TraceInput($"Gesture {generation}: native right down handed back ({reason}).");
        Native.SendSecondaryButton(down: true);
        // Guard against the narrow race where physical WM_RBUTTONUP arrived right while handing back DOWN:
        // always close the pair so Windows never gets stuck with a logical orphan RIGHTDOWN.
        if (!_hooks.PhysicalRightDown)
            Native.SendSecondaryButton(down: false);
    }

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

    private void HealOrphanedStates(long now)
    {
        // Recover from lost WM_*BUTTONUP across UAC/admin UIPI boundaries when not actively swallowing.
        _hooks.SyncPhysicalButtonStates(!_swallowedDesktopRightDown, !_swallowedDesktopMiddleDown);

        // Heal orphaned interaction locks regardless of whether panels are currently open.
        if (_editing && !_windows.Any(window => window.IsVisible && window.IsInlineRenaming))
        {
            _editing = false;
            Paths.Log("Watchdog cleared orphaned inline-edit lock.");
        }
        if (_dragging && !Native.PrimaryButtonDown && _windows.All(window => !window.InDragDrop))
        {
            _dragging = false;
            Paths.Log("Watchdog cleared orphaned drag lock.");
        }
        if (_windows.Count == 0 && (_openMenus.Count > 0 || _manualMenuDepth > 0))
        {
            _openMenus.Clear();
            _manualMenuDepth = 0;
            Paths.Log("Watchdog cleared orphaned menu lock while no panels were open.");
        }
        if (_headerDrag != null && !Native.PrimaryButtonDown)
        {
            _headerDrag = null;
            CloseHint();
        }
        if (_hold != null && !IsButtonDown(_hold.Button) && !_holdFinishQueued)
        {
            // Never murder a valid armed hold whose WM_RBUTTONUP just fired: commit it via FinishHold instead of silently canceling!
            if (_hold.Armed && _hold.Direction != null)
            {
                FinishHold(Native.Cursor());
            }
            else
            {
                _hold.Prefetch?.Cancel();
                _hold = null;
                CloseHint();
            }
        }
        foreach (var window in _windows)
            window.HealStalledReveal(now);

        // Clear swallowed flags based on real hardware hook state plus a 6s failsafe for UAC/secure desktop interruptions.
        if (_swallowedDesktopRightDown && (!_hooks.PhysicalRightDown || now - _swallowedRightSince > 6000))
        {
            if (now - _swallowedRightSince > 6000) _hooks.ForceClearPhysicalButtons();
            _swallowedDesktopRightDown = false;
            _suppressSyntheticClickOnRelease = false;
        }
        if (_swallowedDesktopMiddleDown && (!_hooks.PhysicalMiddleDown || now - _swallowedMiddleSince > 6000))
        {
            if (now - _swallowedMiddleSince > 6000) _hooks.ForceClearPhysicalButtons();
            _swallowedDesktopMiddleDown = false;
            _suppressSyntheticClickOnRelease = false;
        }
        if (_pendingDesktopPress != null)
        {
            bool stillHeld = IsButtonDown(_pendingDesktopPress.Button);
            bool waitingAsyncRelease = _pendingDesktopPress.ReleasedForQuickOpen || _pendingDesktopPress.ReleasedAfterDrag;
            // After a confirmed release the bounded probe owns completion. A delayed UI tick
            // must not discard a fast drag whose hit result is already queued for dispatch.
            bool timedOut = _pendingDesktopPress.Button == GestureButton.Middle && !waitingAsyncRelease && now - _pendingDesktopPress.Since > 550;
            if ((!stillHeld && !waitingAsyncRelease) || timedOut)
            {
                if (timedOut && stillHeld)
                {
                    Paths.Log($"Desktop {_pendingDesktopPress.Button} press resolve timed out at ({_pendingDesktopPress.Down.X:0},{_pendingDesktopPress.Down.Y:0}); window={Native.DescribeWindowAt(_pendingDesktopPress.Down)}");
                    _swallowedDesktopMiddleDown = false;
                }
                _pendingDesktopPress = null;
            }
        }
        if (_hoverSuppression != null && _hoverSuppressionUntil > 0 && now >= _hoverSuppressionUntil)
        {
            _hoverSuppression = null;
            _hoverSuppressionUntil = 0;
        }
    }

    private void Tick(object? sender, EventArgs args)
    {
        if (_disposed || _checking) return;
        long now = Environment.TickCount64;
        long tickGap = _lastTickAt > 0 ? now - _lastTickAt : 0;
        _lastTickAt = now;
        if (tickGap >= 280)
        {
            _lastUiStallAt = now;
            _lastUiStallGapMs = tickGap;
        }
        if (!Native.GetCursorPos(out var position)) return;
        var cursor = new ScreenPoint(position.X, position.Y);
        CheckHookHealth(cursor, now, CanRefreshMouseHook);
        PruneStaleMenus();
        HealOrphanedStates(now);
        if (_busy || _dragging || HasOpenMenus || _editing) return;
        try
        {
            // Edge-triggered auto-dismiss: only dismiss unpinned panels when the user actually switches foreground
            // to a *different* external app after opening (never kill a panel just because focus was already resting on a background app or pinned widget).
            nint currentForeground = Native.ForegroundWindow;
            if (!Pinned && _session.Visibility == SessionVisibility.Visible && !GestureArmed
                && now - _lastOpenedAt > 400
                && currentForeground != 0 && currentForeground != _foregroundAtOpen
                && Native.IsForegroundExternalApp())
            {
                _hooks.ResetKeyStates();
                Dismiss(suppressHoverAtRoot: false);
                return;
            }

            if (_headerDrag != null)
            {
                if (!Native.PrimaryButtonDown) { FinishHeaderDrag(cursor); return; }
                UpdateHeaderDrag(cursor);
                return;
            }
            if (_hold != null && !_holdFinishQueued)
            {
                if (!IsButtonDown(_hold.Button)) { FinishHold(cursor); return; }
                if (Native.ModifiersDown && !_hold.Armed) { CancelNormalHold(); return; }
                UpdateHold(cursor);
            }
            if (_hold is { Armed: false } hold && now - hold.Since >= _preferences.HoldMilliseconds)
            {
                ArmHold(hold);
            }
            if (_hold == null && _candidate is { } candidate)
            {
                // Suppress hover expansion during multi-selection (Ctrl/Shift held or >= 2 items selected in this panel).
                if (Native.ControlDown || Native.ShiftDown || candidate.Parent.SelectedCount >= 2 || candidate.Parent.IsFolderClickSuppressed(candidate.Entry.FullPath))
                {
                    _candidate = null;
                }
                else if (IsShieldedByCorridor(candidate.Parent, cursor, now))
                {
                    candidate.Since = now;
                }
                else if (now - candidate.Since >= _preferences.HoverMilliseconds)
                {
                    _candidate = null;
                    if (candidate.Parent.IsVisible && candidate.Anchor.Contains(cursor))
                        OpenChild(candidate.Parent, candidate.Entry.NavigablePath, candidate.Anchor, ExpandDirection.Right, false, candidate.Entry.FullPath);
                }
            }

            // Optional auto-hide (off by default; user-configurable in Settings).
            EvaluateAutoHideAt(cursor, now);
        }
        catch (Exception error) { Paths.Log("Polling: " + error); Report(I18n.T("status.expandFailed")); }
    }

    private nint DesktopTriggerViewAt(ScreenPoint point, bool trace)
    {
        nint view = Native.DesktopListViewAt(point, out string hitClass, out string rootClass);
        string? passReason = view == 0 ? "outside desktop list"
            : _desktopHoverPaused ? "paused" : _preferences.TestOnly ? "test mode"
            : Native.ModifiersDown ? "modifier" : null;
        if (trace && passReason != null)
            Paths.TraceInput($"Right down passed to Windows ({passReason}); hit={hitClass}, root={rootClass}.");
        return passReason == null ? view : 0;
    }

    private async void BeginDesktopPress(ScreenPoint downPoint, int generation, GestureButton button)
    {
        bool isRight = button == GestureButton.Right;
        if (_disposed || _busy || _checking || _dragging || _editing || HasOpenMenus || _desktopHoverPaused || _preferences.TestOnly)
        {
            if (isRight && _swallowedDesktopRightDown && generation == _desktopPressGeneration)
            {
                HandBackSwallowedRightPress(downPoint, generation, "interaction blocked");
            }
            else if (!isRight && _swallowedDesktopMiddleDown && generation == _desktopPressGeneration)
            {
                _swallowedDesktopMiddleDown = false;
            }
            return;
        }
        bool activeSwallow = isRight ? _swallowedDesktopRightDown : _swallowedDesktopMiddleDown;
        var existingPending = _pendingDesktopPress is { } cur && cur.Generation == generation ? cur : null;
        if (generation != _desktopPressGeneration || (isRight && !activeSwallow && existingPending is not { ReleasedAfterDrag: true })) return;
        var initialCursor = Native.Cursor();
        var pending = existingPending ?? new PendingDesktopPress
        {
            Generation = generation,
            Button = button,
            ReleasedForQuickOpen = !isRight && !_hooks.PhysicalMiddleDown,
            Down = downPoint,
            Last = initialCursor,
            MaxDistance = Distance(downPoint, initialCursor),
            Since = Environment.TickCount64
        };
        pending.Last = initialCursor;
        double initialMoved = Distance(downPoint, initialCursor);
        if (initialMoved > pending.MaxDistance) pending.MaxDistance = initialMoved;
        _pendingDesktopPress = pending;
        try
        {
            nint knownView = isRight ? _swallowedRightView : 0;
            var (timedOut, hit) = await DesktopResolver.ResolveWithTimeoutAsync(downPoint, 350, knownView);
            if (timedOut && ReferenceEquals(_pendingDesktopPress, pending) && (pending.ReleasedAfterDrag || _swallowedDesktopRightDown)
                && !_disposed && !_busy && !_desktopHoverPaused && !Native.ModifiersDown
                && isRight && knownView != 0 && Native.DesktopListViewAt(downPoint) == knownView)
            {
                // A cold Explorer probe can time out after the button was already released.
                // Keep ownership across a slow lookup, including while the button is still held.
                (timedOut, hit) = await DesktopResolver.ResolveWithTimeoutAsync(downPoint, 350, knownView);
            }
            if (isRight)
                Paths.TraceInput($"Gesture {generation}: hit-test={(timedOut ? "timeout" : hit == null ? "no-folder" : hit.Error != null ? "unavailable" : "folder")}, current={ReferenceEquals(_pendingDesktopPress, pending)}.");

            if (_disposed || _busy || _pendingDesktopPress == null || _pendingDesktopPress.Generation != generation || generation != _desktopPressGeneration) return;
            _pendingDesktopPress = null;

            if (pending.ReleasedAfterDrag)
            {
                OpenReleasedDesktopDrag(pending, hit);
                return;
            }

            if (!isRight && pending.ReleasedForQuickOpen)
            {
                if (hit is { Error: null })
                {
                    OpenRoot(hit.Path, hit.IconBounds, ExpandDirection.Right, false, hitBounds: hit.Bounds, activateOnOpen: false);
                    Report(I18n.F("status.middleExpandedFolder", Paths.DisplayName(hit.Path)));
                }
                else if (hit?.Error is { } error)
                {
                    ShowItemTip(error, downPoint);
                }
                return;
            }

            bool stillHeld = isRight ? (_hooks.PhysicalRightDown && _swallowedDesktopRightDown) : (_hooks.PhysicalMiddleDown && _swallowedDesktopMiddleDown);
            if (!stillHeld) return;

            if (!CanArmDesktopHold(hit, timedOut, Native.ModifiersDown, out bool returnToWindows))
            {
                if (isRight && returnToWindows)
                {
                    // Give the desktop its native right press on blank space and ordinary files.
                    HandBackSwallowedRightPress(downPoint, generation, hit == null ? "no folder" : "modifier");
                }
                return;
            }

            if (_hold != null)
            {
                _hold.Prefetch?.Cancel();
                _hold = null;
                CloseHint();
            }
            var prefetch = hit.Error == null && AccessPolicy.Allows(hit.Path) && Directory.Exists(hit.Path)
                ? FolderPrefetch.Start(hit.Path, _preferences)
                : null;
            var hold = new Hold
            {
                DesktopGeneration = isRight ? generation : 0,
                Path = hit.Path,
                Error = hit.Error,
                Anchor = hit.IconBounds,
                HitBounds = hit.Bounds,
                Button = button,
                Down = pending.Down,
                Last = pending.Last,
                Prefetch = prefetch,
                Since = pending.Since
            };
            _hold = hold;
            // If user already started sliding during the ~5-15ms async probe, arm smoothly immediately!
            UpdateHold(hold.Last);
        }
        catch (Exception error)
        {
            if (_pendingDesktopPress?.Generation == generation) _pendingDesktopPress = null;
            if (isRight && _swallowedDesktopRightDown && generation == _desktopPressGeneration)
            {
                Paths.TraceInput($"Gesture {generation}: hit test failed; retaining button pair.");
            }
            Paths.Log($"Desktop {button} press probe: " + error.Message);
        }
    }

    private static bool CanArmDesktopHold([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] DesktopHit? hit,
        bool timedOut, bool modifiersDown, out bool returnToWindows)
    {
        returnToWindows = !timedOut && (hit == null || modifiersDown);
        return !timedOut && hit != null && !modifiersDown;
    }

    private void OpenReleasedDesktopDrag(PendingDesktopPress press, DesktopHit? hit)
    {
        if (hit == null || Native.ModifiersDown) return;
        if (hit.Error != null) { ShowItemTip(hit.Error, press.Down); return; }
        double scale = Native.ScaleForPoint(hit.IconBounds.Center);
        if (DirectionGesture.Resolve(press.Down, press.Down, press.ReleasedPoint, 9 * scale) is not { } direction) return;
        bool right = press.Button == GestureButton.Right;
        OpenRoot(hit.Path, hit.IconBounds, direction, true, hitBounds: hit.Bounds, activateOnOpen: false, gestureId: right ? press.Generation : 0);
        if (_windows.Count == 0) return;
        var actual = _windows[0].ActualDirection;
        Report(actual == direction
            ? I18n.F(right ? "status.expanded" : "status.expandedMiddle", DirectionName(actual))
            : I18n.F("status.expandedFallback", DirectionName(actual)));
        SaveDiagnostics();
    }

    private void OpenDesktopQuickMiddle(Hold hold)
    {
        _holdFinishQueued = false;
        var prefetch = hold.Prefetch;
        _hold = null;
        CloseHint();
        if (hold.Error != null) { prefetch?.Cancel(); ShowItemTip(hold.Error, hold.Down); return; }
        OpenRoot(hold.Path, hold.Anchor, ExpandDirection.Right, false, prefetched: prefetch, hitBounds: hold.HitBounds, activateOnOpen: false);
        Report(I18n.F("status.middleExpandedFolder", Paths.DisplayName(hold.Path)));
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
        if (_checking) Native.SendToBack(new WindowInteropHelper(_hint).Handle);
        Report(I18n.T("status.dragPrompt")); UpdateHold(hold.Last);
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
        long since = _candidate is { } old && old.Parent == parent && FileOperations.Same(old.Entry.FullPath, entry.FullPath) ? old.Since : Environment.TickCount64;
        _candidate = new(parent, entry, anchor, since);
    }
    internal void CancelCandidate(PanelWindow parent)
    {
        if (_candidate?.Parent == parent) _candidate = null;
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

    internal bool TogglePreviewFor(PanelWindow panel, FileEntry? explicitEntry = null, ScreenPoint? screenPoint = null)
    {
        if (_busy || _editing || _dragging || GestureArmed) return false;
        var cursor = screenPoint ?? Native.Cursor();
        var entry = explicitEntry ?? panel.EntryAtCursor(cursor) ?? panel.SelectedEntry;
        ScreenRect? customAnchor = null;
        if (entry == null && _windows.Count > 0 && ReferenceEquals(panel, _windows[0])
            && (_rootAnchor.Contains(cursor) || (_rootHitBounds.Width > 0 && _rootHitBounds.Contains(cursor)))
            && Directory.Exists(panel.State.Path))
        {
            // Pointer is still resting on the desktop root folder icon right after hover-open.
            var info = new DirectoryInfo(panel.State.Path);
            entry = new FileEntry(panel.State.Path, Paths.DisplayName(panel.State.Path), true, ShellIcons.For(panel.State.Path, true, false), info.LastWriteTimeUtc, 0);
            customAnchor = _rootAnchor;
        }
        if (entry == null)
        {
            if (IsPreviewOpen) { ClosePreview(); return true; }
            return false;
        }
        if (IsPreviewOpen && _preview != null && FileOperations.Same(_preview.CurrentPath, entry.FullPath))
        {
            ClosePreview();
            return true;
        }
        ShowPreview(panel, entry, customAnchor);
        return true;
    }

    internal void SyncPreviewSelection(PanelWindow panel, FileEntry? entry)
    {
        if (!IsPreviewOpen || !ReferenceEquals(_previewOwner, panel) || entry == null) return;
        ShowPreview(panel, entry);
    }

    private void ShowPreview(PanelWindow panel, FileEntry entry, ScreenRect? explicitAnchor = null)
    {
        // If this file is already open in a pinned independent preview window, bring it forward instead of duplicating.
        var existingPinned = _pinnedPreviews.FirstOrDefault(window => window.IsVisible && FileOperations.Same(window.CurrentPath, entry.FullPath));
        if (existingPinned != null)
        {
            if (!_checking) existingPinned.Activate();
            Report(I18n.F("status.previewAlreadyPinned", entry.Name));
            return;
        }

        _leaveSince = 0;
        var anchor = explicitAnchor ?? panel.ItemBounds(entry.FullPath) ?? panel.CardBounds;
        var preferred = panel.ActualDirection == ExpandDirection.Left ? ExpandDirection.Left : ExpandDirection.Right;
        if (_preview == null || !_preview.IsLoaded)
        {
            _preview?.Close();
            QuickPreviewWindow? created = null;
            created = new QuickPreviewWindow(
                ShouldPanelsBeTopmost,
                allowNativeHost: !_checking,
                checkMode: _checking,
                openExternal: (win, path) => { if (!win.IsPinned) ClosePreview(); OpenFile(path); },
                requestPin: TryPinPreview,
                pinChanged: OnPreviewPinChanged,
                closeRequested: CloseSpecificPreview);
            created.Closed += (_, _) =>
            {
                if (ReferenceEquals(_preview, created)) { _preview = null; _previewOwner = null; }
                _pinnedPreviews.Remove(created);
            };
            _preview = created;
        }
        else
        {
            _preview.SetTopmostMode(ShouldPanelsBeTopmost);
        }
        _previewOwner = panel;
        _preview.ShowEntry(entry, anchor, panel.CardBounds, preferred);
        RefreshPanelBoundsCache();
        Report(I18n.F("status.quickPreviewOpened", entry.Name));
    }

    internal bool TryPinPreview(QuickPreviewWindow window)
    {
        if (window.IsPinned) return true;
        if (_preferences.MaxPinnedPreviews <= 0)
        {
            ShowItemTip(I18n.T("status.pinnedPreviewDisabled"), window.ScreenBounds.Center);
            return false;
        }
        if (_pinnedPreviews.Count >= _preferences.MaxPinnedPreviews)
        {
            ShowItemTip(I18n.F("status.pinnedPreviewLimit", _preferences.MaxPinnedPreviews), window.ScreenBounds.Center);
            return false;
        }
        if (ReferenceEquals(_preview, window))
        {
            _preview = null;
            _previewOwner = null;
        }
        if (!_pinnedPreviews.Contains(window)) _pinnedPreviews.Add(window);
        return true;
    }

    private void OnPreviewPinChanged(QuickPreviewWindow window, PinMode mode)
    {
        Report(mode == PinMode.Topmost
            ? I18n.T("status.pinnedPreviewTopmost")
            : I18n.F("status.pinnedPreviewCreated", _pinnedPreviews.Count, _preferences.MaxPinnedPreviews));
    }

    internal void CloseSpecificPreview(QuickPreviewWindow window)
    {
        if (ReferenceEquals(_preview, window))
        {
            ClosePreview();
            return;
        }
        _pinnedPreviews.Remove(window);
        try { window.Close(); } catch { }
        RefreshPanelBoundsCache();
    }

    internal void ClosePreview()
    {
        // Only closes the ephemeral quick-look preview; pinned independent windows remain open until explicitly closed.
        var preview = _preview;
        _preview = null;
        _previewOwner = null;
        if (preview != null)
        {
            try { preview.Close(); } catch { }
        }
        RefreshPanelBoundsCache();
    }

    internal void CloseAllPinnedPreviews()
    {
        foreach (var pinned in _pinnedPreviews.ToArray())
        {
            try { pinned.Close(); } catch { }
        }
        _pinnedPreviews.Clear();
        RefreshPanelBoundsCache();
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

    private void QueueOutsideDismiss(ScreenPoint point, int message)
    {
        if (Pinned || _session.Visibility != SessionVisibility.Visible || _windows.Count == 0
            || InsidePanelsFast(point) || Native.IsOurs(point)) return;
        var root = _windows[0];
        int generation = _desktopPressGeneration;
        DispatchUi(() =>
        {
            if (_disposed || _busy || Pinned || _session.Visibility != SessionVisibility.Visible
                || !OutsidePressStillApplies(root, generation) || InsidePanels(point) || Native.IsOurs(point)) return;
            Dismiss(reason: $"outside-button-0x{message:X}");
        });
    }

    private bool OutsidePressStillApplies(PanelWindow root, int generation)
        => generation == _desktopPressGeneration && _windows.Count > 0 && ReferenceEquals(root, _windows[0]);

    private bool MouseInput(int message, ScreenPoint point)
    {
        if (_disposed || _checking) return false;
        if (_busy || _dragging)
        {
            if (message == 0x0204) Paths.TraceInput($"Right down passed to Windows (busy={_busy}, dragging={_dragging}).");
            return false;
        }
        try
        {
            if (message is 0x0201 or 0x0204 or 0x0207 && _pendingDesktopPress is { ReleasedAfterDrag: true } released)
            {
                Paths.TraceInput($"Gesture {released.Generation}: superseded by a new press.");
                _pendingDesktopPress = null;
                ++_desktopPressGeneration;
            }
            if (message is 0x0201 or 0x0204 or 0x0207 && _activeTrayMenu is { } trayMenu && !trayMenu.ContainsPoint(point))
            {
                DispatchUi(trayMenu.Dismiss);
            }
            if (message == 0x0201)
            {
                // Never run synchronous WPF Close / COM Unload inside WH_MOUSE_LL: use cached rects so hook returns in microseconds.
                QueueOutsideDismiss(point, message);
            }
            else if (message == 0x0204)
            {
                nint view = DesktopRightTriggerEnabled ? DesktopTriggerViewAt(point, trace: true) : 0;
                if (!DesktopRightTriggerEnabled) Paths.TraceInput("Right down passed to Windows (right trigger disabled).");
                if (view != 0)
                {
                    int gen = ++_desktopPressGeneration;
                    Paths.TraceInput($"Gesture {gen}: desktop right down.");
                    _swallowedDesktopRightDown = true;
                    _swallowedRightView = view;
                    _swallowedRightSince = Environment.TickCount64;
                    _suppressSyntheticClickOnRelease = false;
                    _swallowedDownPoint = point;
                    // Create _pendingDesktopPress synchronously inside WM_RBUTTONDOWN so a fast right-drag release
                    // arriving before DispatchUi executes BeginDesktopPress is never dropped as an unarmed click.
                    _pendingDesktopPress = new PendingDesktopPress
                    {
                        Generation = gen,
                        Button = GestureButton.Right,
                        Down = point,
                        Last = point,
                        MaxDistance = 0,
                        Since = _swallowedRightSince
                    };
                    DispatchUi(() => BeginDesktopPress(point, gen, GestureButton.Right));
                    return true;
                }
                QueueOutsideDismiss(point, message);
            }
            else if (message == 0x0207)
            {
                if (DesktopMiddleTriggerEnabled && DesktopTriggerViewAt(point, trace: false) != 0)
                {
                    int gen = ++_desktopPressGeneration;
                    _swallowedDesktopMiddleDown = true;
                    _swallowedMiddleSince = Environment.TickCount64;
                    _suppressSyntheticClickOnRelease = false;
                    _pendingDesktopPress = new PendingDesktopPress
                    {
                        Generation = gen,
                        Button = GestureButton.Middle,
                        Down = point,
                        Last = point,
                        MaxDistance = 0,
                        Since = _swallowedMiddleSince
                    };
                    DispatchUi(() => BeginDesktopPress(point, gen, GestureButton.Middle));
                    return true;
                }
                QueueOutsideDismiss(point, message);
            }
            else if (message == 0x0200)
            {
                if (Distance(_lastPointerPoint, point) >= 1)
                {
                    _lastPointerPoint = point;
                    _lastPointerMovedAt = Environment.TickCount64;
                }
                if (_pendingDesktopPress != null)
                {
                    _pendingDesktopPress.Last = point;
                    double moved = Distance(_pendingDesktopPress.Down, point);
                    if (moved > _pendingDesktopPress.MaxDistance) _pendingDesktopPress.MaxDistance = moved;
                }
                if (_headerDrag != null) UpdateHeaderDrag(point);
                else if (_hold != null) UpdateHold(point);
            }
            else if (message == 0x0202 && _headerDrag != null)
            {
                // NEVER swallow WM_LBUTTONUP in WH_MOUSE_LL: swallowing UP after passing DOWN leaves Windows thinking LBUTTON is stuck down.
                if (_headerDrag.Armed) DispatchUi(() => FinishHeaderDrag(point));
                else _headerDrag = null;
                return false;
            }
            else if (message == 0x0205 && _swallowedDesktopRightDown)
            {
                Paths.TraceInput($"Gesture {_desktopPressGeneration}: right up, distance={Distance(_swallowedDownPoint, point):0}, pendingHit={_pendingDesktopPress != null}, armed={_hold?.Armed == true}.");
                // 1:1 paired swallow of WM_RBUTTONUP matching our swallowed WM_RBUTTONDOWN (keeps OS button state 100% clean).
                _swallowedDesktopRightDown = false;
                bool suppressClick = _suppressSyntheticClickOnRelease;
                _suppressSyntheticClickOnRelease = false;
                var clickPoint = _swallowedDownPoint;

                if (_hold is { Armed: true, Button: GestureButton.Right })
                {
                    _desktopPressGeneration++;
                    _pendingDesktopPress = null;
                    _suppressContextMenuUntil = Environment.TickCount64 + 320;
                    _holdFinishQueued = true;
                    DispatchUi(() => FinishHold(point));
                    return true;
                }
                if (_hold is { Armed: false, Button: GestureButton.Right } quickRightHold && !suppressClick)
                {
                    double scale = Native.ScaleForPoint(quickRightHold.Anchor.Center);
                    var quickDir = DirectionGesture.Resolve(quickRightHold.IconCenter ?? quickRightHold.Down, quickRightHold.Down, point, 9 * scale);
                    if (quickDir != null)
                    {
                        _desktopPressGeneration++;
                        _pendingDesktopPress = null;
                        quickRightHold.Armed = true;
                        quickRightHold.Direction = quickDir;
                        _suppressContextMenuUntil = Environment.TickCount64 + 320;
                        _holdFinishQueued = true;
                        DispatchUi(() => FinishHold(point));
                        return true;
                    }
                }
                if (_pendingDesktopPress is { Button: GestureButton.Right } pendingRight && !suppressClick)
                {
                    double moved = Math.Max(pendingRight.MaxDistance, Distance(pendingRight.Down, point));
                    if (moved >= 9 * Native.ScaleForPoint(pendingRight.Down))
                    {
                        // Fast flick-drag completed before the async probe finished: defer to probe completion instead of popping a stray menu.
                        pendingRight.ReleasedAfterDrag = true;
                        pendingRight.ReleasedPoint = point;
                        _suppressContextMenuUntil = Environment.TickCount64 + 320;
                        return true;
                    }
                }

                bool hadPendingProbe = _pendingDesktopPress != null;
                int replayGeneration = ++_desktopPressGeneration;
                nint rightView = _swallowedRightView;
                _pendingDesktopPress = null;
                DispatchUi(() =>
                {
                    if (_disposed || replayGeneration != _desktopPressGeneration) return;
                    _hold?.Prefetch?.Cancel();
                    _hold = null;
                    CloseHint();
                    bool closedPanel = false;
                    if (!Pinned && _session.Visibility == SessionVisibility.Visible && !InsidePanels(clickPoint) && !Native.IsOurs(clickPoint))
                    {
                        // Close immediately (no 90ms delayed Close) so retiring windows never interrupt Windows 11's XAML context menu mid-render.
                        Dismiss(suppressHoverAtRoot: false, immediate: true);
                        closedPanel = true;
                    }
                    if (!suppressClick)
                        _ = ReplayDesktopRightClickAsync(clickPoint, rightView, replayGeneration, closedPanel ? 24 : hadPendingProbe ? 16 : 0);
                });
                return true;
            }
            else if (message == 0x0208 && _swallowedDesktopMiddleDown)
            {
                _swallowedDesktopMiddleDown = false;
                bool suppressQuick = _suppressSyntheticClickOnRelease;
                _suppressSyntheticClickOnRelease = false;
                if (_hold is { Armed: true, Button: GestureButton.Middle })
                {
                    _desktopPressGeneration++;
                    _pendingDesktopPress = null;
                    _holdFinishQueued = true;
                    DispatchUi(() => FinishHold(point));
                }
                else if (_hold is { Armed: false, Button: GestureButton.Middle } quickHold && !suppressQuick)
                {
                    _desktopPressGeneration++;
                    _pendingDesktopPress = null;
                    double scale = Native.ScaleForPoint(quickHold.Anchor.Center);
                    var quickDir = DirectionGesture.Resolve(quickHold.IconCenter ?? quickHold.Down, quickHold.Down, point, 9 * scale);
                    if (quickDir != null)
                    {
                        quickHold.Armed = true;
                        quickHold.Direction = quickDir;
                        _holdFinishQueued = true;
                        DispatchUi(() => FinishHold(point));
                    }
                    else
                    {
                        DispatchUi(() => OpenDesktopQuickMiddle(quickHold));
                    }
                }
                else if (_pendingDesktopPress is { Button: GestureButton.Middle } pendingMiddle && !suppressQuick)
                {
                    double moved = Math.Max(pendingMiddle.MaxDistance, Distance(pendingMiddle.Down, point));
                    if (moved >= 9 * Native.ScaleForPoint(pendingMiddle.Down))
                    {
                        pendingMiddle.ReleasedAfterDrag = true;
                        pendingMiddle.ReleasedPoint = point;
                    }
                    else
                    {
                        // Probe still running (~5ms): flag it so when it finishes it opens the folder immediately.
                        pendingMiddle.ReleasedForQuickOpen = true;
                    }
                }
                else
                {
                    _desktopPressGeneration++;
                    _pendingDesktopPress = null;
                    DispatchUi(() => { _hold = null; CloseHint(); });
                }
                return true;
            }
            else if (message == 0x0205 && _pendingDesktopPress != null)
            {
                _pendingDesktopPress = null;
                QueueOutsideDismiss(point, message);
                return false;
            }
            else if (message == 0x0205 && _hold != null)
            {
                // NEVER swallow WM_RBUTTONUP in WH_MOUSE_LL: swallowing UP after passing DOWN leaves Windows thinking RBUTTON is stuck down
                // (which makes left-clicks behave like right-clicks in other windows). Panel menus check the suppression interval.
                if (_hold.Armed) _suppressContextMenuUntil = Environment.TickCount64 + 320;
                _holdFinishQueued = true;
                DispatchUi(() => FinishHold(point));
                return false;
            }
        }
        catch (Exception error) { Paths.Log("Input: " + error); DispatchUi(() => { CancelGesture(); CancelHeaderDrag(); }); }
        return false;
    }

    private async Task ReplayDesktopRightClickAsync(ScreenPoint downPoint, nint view, int generation, int delayMilliseconds)
    {
        // Let a retiring panel release focus before replaying a tap to the desktop.
        if (delayMilliseconds > 0) await Task.Delay(delayMilliseconds);
        if (_disposed || _desktopHoverPaused
            || generation != _desktopPressGeneration || _hooks.PhysicalRightDown
            || Native.PrimaryButtonDown || Native.ModifiersDown) return;

        var cursor = Native.Cursor();
        if (Distance(downPoint, cursor) <= 12 * Native.ScaleForPoint(downPoint)
            && view != 0 && Native.DesktopListViewAt(cursor) == view)
            Native.SendSecondaryClick();
    }

    private bool InsidePanels(ScreenPoint point)
        => _windows.Any(window => window.IsVisible && window.InteractiveBounds.Contains(point))
           || (_preview is { IsVisible: true } preview && preview.ScreenBounds.Contains(point))
           || _pinnedPreviews.Any(pinned => pinned.IsVisible && pinned.ScreenBounds.Contains(point));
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
                    OpenRoot(hold.Path, hold.Anchor, dir, true, prefetched: hold.Prefetch, hitBounds: hold.HitBounds, activateOnOpen: false, gestureId: hold.DesktopGeneration);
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
        double scale = Native.ScaleForPoint(hold.Anchor.Center);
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
        // Option A: keep the UI thread 100% dedicated to 60fps gesture rendering during drag while background prefetch prepares entries;
        // commit panel creation instantaneously on release for zero-stutter responsiveness.
        _hint?.UpdateVector(visualAnchor, origin, point, direction);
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
            _hint?.UpdateVector(drag.Panel.HeaderBounds, drag.Down, point, drag.Panel.ActualDirection);
            return;
        }
        drag.Direction = direction;
        RedirectPanel(drag.Panel, direction.Value);
        _hint?.UpdateVector(drag.Panel.HeaderBounds, drag.Down, point, drag.Panel.ActualDirection);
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

    private static double Distance(ScreenPoint first, ScreenPoint second) => Math.Sqrt(Math.Pow(first.X - second.X, 2) + Math.Pow(first.Y - second.Y, 2));
    internal static string DirectionName(ExpandDirection direction) => direction switch { ExpandDirection.Left => I18n.T("status.dir.left"), ExpandDirection.Up => I18n.T("status.dir.up"), ExpandDirection.Down => I18n.T("status.dir.down"), _ => I18n.T("status.dir.right") };
    internal static string DirectionGlyph(ExpandDirection direction) => direction switch { ExpandDirection.Left => "◂", ExpandDirection.Up => "▴", ExpandDirection.Down => "▾", _ => "▸" };

    internal void OpenRoot(string path, ScreenRect anchor, ExpandDirection direction, bool manual, bool keepRecalledTopmost = false, FolderPrefetch? prefetched = null, ScreenRect? hitBounds = null, bool activateOnOpen = true, int gestureId = 0)
    {
        if (_busy || !AccessPolicy.Allows(path) || !Directory.Exists(path))
        {
            if (gestureId != 0) Paths.TraceInput($"Gesture {gestureId}: root unavailable or busy.");
            prefetched?.Cancel(); return;
        }
        if (!keepRecalledTopmost) _recalledTopmost = false;
        _candidate = null;
        _leaveSince = 0;
        _lastOpenedAt = Environment.TickCount64;
        RememberRootPath(path);
        var result = _session.VisitRoot(path);
        if (gestureId != 0) Paths.TraceInput($"Gesture {gestureId}: open root ({result}).");
        if (result != RootVisit.Fresh && _windows.Count > 0) _windows[0].DesktopGestureId = gestureId;
        _rootAnchor = anchor;
        _rootHitBounds = hitBounds ?? anchor;
        if (result == RootVisit.Restored)
        {
            prefetched?.Cancel();
            CheckMissingDirectories();
            foreach (var window in _windows) { window.SetPinnedVisual(_pinMode); window.SetTopmostMode(ShouldPanelsBeTopmost); window.Reveal(window.State.Direction); }
            if (manual && _windows.Count > 0) { _session.Levels[0].Direction = direction; _session.Levels[0].ManualDirection = true; PlaceWindow(0, direction, true); }
            RefreshBranchHighlights();
            RefreshPanelElevation(_windows.LastOrDefault());
            RefreshPanelBoundsCache();
            if (activateOnOpen && !_checking && _windows.Count > 0 && Native.IsSafeToAutoActivate()) _windows[^1].ActivateForHover();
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
                foreach (var window in _windows) { window.SetPinnedVisual(_pinMode); window.SetTopmostMode(ShouldPanelsBeTopmost); window.Reveal(window.State.Direction); }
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
            _windows[0].Reveal(direction);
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
        if (activateOnOpen && !_checking && _windows.Count > 0 && Native.IsSafeToAutoActivate()) _windows[^1].ActivateForHover();
        _foregroundAtOpen = Native.ForegroundWindow;
        Report(I18n.T("status.expandedFirst")); SaveDiagnostics();
    }

    internal void OpenChild(PanelWindow parent, string path, ScreenRect anchor, ExpandDirection direction, bool manual, string? sourceEntryPath = null, FolderPrefetch? prefetched = null)
    {
        if (_busy || !AccessPolicy.Allows(path) || !Directory.Exists(path)) { prefetched?.Cancel(); return; }
        int parentIndex = _windows.IndexOf(parent);
        if (parentIndex < 0 || !parent.IsVisible) { prefetched?.Cancel(); return; }
        _candidate = null;
        _leaveSince = 0;
        _lastOpenedAt = Environment.TickCount64;
        bool changed = _session.OpenChild(parentIndex, path, direction, manual, sourceEntryPath);
        int index = parentIndex + 1;
        if (changed)
        {
            if (_previewOwner != null && _windows.IndexOf(_previewOwner) >= index) ClosePreview();
            CloseWindowsFrom(index);
            _windows.Add(CreateWindow(index, prefetched, initiallyElevated: true)); _windows[index].SourceRow = anchor;
            PlaceWindow(index, _session.Levels[index].Direction, _session.Levels[index].ManualDirection);
            _windows[index].Reveal(direction);
        }
        else
        {
            prefetched?.Cancel();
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

    private PanelWindow CreateWindow(int index, FolderPrefetch? prefetched = null, bool initiallyElevated = false)
    {
        var window = new PanelWindow(this, _preferences, index, _session.Levels[index], prefetched, initiallyElevated);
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
    private void CancelGesture()
    {
        _holdFinishQueued = false;
        var hold = _hold; _hold = null; hold?.Prefetch?.Cancel(); CloseHint();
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
        _hint?.HideGesture();
        _hint = null;
        NotifyGestureActivity(false);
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
    internal string? AskName(PanelWindow owner, string title, string current, bool fileName = false)
    {
        if (_busy || _editing || GestureArmed || !_windows.Contains(owner) || !owner.IsVisible) return null;
        owner.RememberKeyboardFocus();
        _hold?.Prefetch?.Cancel();
        _busy = true; _candidate = null; _hold = null; _headerDrag = null; CloseHint();
        try { return NameDialog.Ask(owner, title, current, fileName); }
        finally { _busy = false; CheckMissingDirectories(); Application.Current.Dispatcher.BeginInvoke(new Action(RefreshViews), DispatcherPriority.Background); }
    }
    internal void SystemMenu(PanelWindow owner, string[] paths, Func<string, bool> route)
    {
        if (_busy || _editing || GestureArmed || !_windows.Contains(owner) || !owner.IsVisible) return;
        _hold?.Prefetch?.Cancel();
        _busy = true; _candidate = null; _hold = null; _headerDrag = null; CloseHint();
        foreach (var window in _windows) window.SetTopmostMode(false);
        try { ShellContextMenu.Show(owner, paths, route); }
        catch (Exception error) { Paths.Log("System menu: " + error); MessageBox.Show(owner, I18n.F("status.systemMenuFailed", error.Message), I18n.T("app.name")); }
        finally { _busy = false; SyncTopmost(); CheckMissingDirectories(); Application.Current.Dispatcher.BeginInvoke(new Action(RefreshViews), DispatcherPriority.Background); }
    }
    internal async Task<bool> OperateAsync(IReadOnlyList<ShellRequest> requests, PanelWindow owner, ManualPlacement? placement = null)
    {
        if (_busy || GestureArmed || requests.Count == 0 || !_windows.Contains(owner) || !owner.IsVisible) return false;
        bool complete = false;
        owner.RememberKeyboardFocus();
        _hold?.Prefetch?.Cancel();
        _busy = true; _candidate = null; _hold = null; _headerDrag = null; CloseHint();
        foreach (var window in _windows) window.SetTopmostMode(false);
        try
        {
            Report(I18n.T("status.processingFiles"));
            int undoBefore = _files.UndoCount;
            var nativeRequests = requests.Where(request => placement == null || request.Action != FileAction.Move || !FileOperations.Same(Path.GetDirectoryName(request.Source), placement.Folder)).ToArray();
            var changes = nativeRequests.Length == 0 ? new List<ShellChange>() : await _files.ExecuteAsync(nativeRequests, new WindowInteropHelper(owner).Handle);
            complete = changes.Count == nativeRequests.Length;
            foreach (var window in _windows) window.ApplyChanges(changes);
            var names = changes.Where(change => change.Actual != null && FileOperations.Same(Path.GetDirectoryName(change.Actual), placement?.Folder)).Select(change => Path.GetFileName(change.Actual!))
                .Concat(placement == null ? [] : requests.Where(request => request.Action == FileAction.Move && FileOperations.Same(Path.GetDirectoryName(request.Source), placement.Folder)).Select(request => Path.GetFileName(request.Source))).ToArray();
            bool ordered = await SaveOrderChangesAsync(changes, placement, names, _files.UndoCount > undoBefore);
            Report(ordered ? I18n.T("status.orderSavedUndoable") : changes.Count == 0 ? I18n.T("status.noFileChanges") : I18n.F("status.opsCompletedUndoable", changes.Count));
        }
        catch (OperationCanceledException) { Report(I18n.T("status.opsCancelledPartial")); }
        catch (Exception error) { Paths.Log("File operation: " + error); MessageBox.Show(owner, error.Message, I18n.T("app.name"), MessageBoxButton.OK, MessageBoxImage.Information); }
        finally
        {
            _busy = false;
            SyncTopmost();
            CheckMissingDirectories();
            foreach (var window in _windows.ToArray()) await window.ReloadAsync();
            SaveDiagnostics();
        }
        return complete;
    }
    internal async Task UndoAsync(PanelWindow owner)
    {
        if (_busy || _editing || GestureArmed || !_windows.Contains(owner) || !owner.IsVisible) return;
        if (!CanUndo) { Report(I18n.T("status.nothingToUndo")); return; }
        owner.RememberKeyboardFocus();
        _hold?.Prefetch?.Cancel();
        _busy = true; _candidate = null; _hold = null; _headerDrag = null; CloseHint();
        foreach (var window in _windows) window.SetTopmostMode(false);
        try
        {
            bool undone = await _files.UndoAsync(new WindowInteropHelper(owner).Handle, message => Application.Current.Dispatcher.Invoke(() => MessageBox.Show(owner, message, I18n.T("status.undoConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes));
            foreach (var window in _windows) window.ApplyChanges(_files.LastUndone);
            Report(undone ? I18n.T("status.undone") : I18n.T("status.undoNoneOrCancelled"));
        }
        catch (OperationCanceledException) { Report(I18n.T("status.undoCancelled")); }
        catch (Exception error) { Paths.Log("Undo: " + error); MessageBox.Show(owner, error.Message, I18n.T("app.name"), MessageBoxButton.OK, MessageBoxImage.Information); }
        finally { _busy = false; SyncTopmost(); CheckMissingDirectories(); foreach (var window in _windows.ToArray()) await window.ReloadAsync(); SaveDiagnostics(); }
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
                mode = _preferences.TestOnly ? "test-directory-only" : "desktop-local-folders", visibility = _session.Visibility.ToString(), pinned = Pinned, pinMode = _pinMode.ToString(), gesture = GestureArmed,
                layers = _windows.Select(window => new { path = window.State.Path, visible = window.IsVisible, direction = window.State.Direction.ToString(), bounds = window.ScreenBounds, source = window.SourceRow, scrollOffset = window.State.ScrollOffset, selected = window.State.SelectedPaths, items = window.EntryCount })
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception error) { Paths.Log("Diagnostics: " + error.Message); }
    }
    public void Dispose()
    {
        _disposed = true; _activeTrayMenu = null; SystemEvents.SessionSwitch -= OnSessionSwitch; SystemEvents.PowerModeChanged -= OnPowerModeChanged; _timer.Stop(); _diagnosticTimer.Stop(); _saveRootTimer.Stop(); _hooks.Dispose(); CloseHint(); _hintPool?.DisposeWindow(); _hintPool = null; ClosePreview(); CloseAllPinnedPreviews(); _desktopTip?.Close(); CloseWindowsFrom(0); _session.Dismiss(); _files.Dispose(); WriteDiagnostics();
    }
}
