using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using FolderTrail.Core;
using ExpandDirection = FolderTrail.Core.ExpandDirection;

namespace FolderTrail;

internal sealed partial class BrowserController
{
    private readonly InputHooks _hooks;

    private PendingDesktopPress? _pendingDesktopPress;
    private int _desktopPressGeneration;
    private bool _swallowedDesktopRightDown;
    private long _swallowedRightSince;
    private bool _swallowedDesktopMiddleDown;
    private long _swallowedMiddleSince;
    private bool _suppressSyntheticClickOnRelease;
    private ScreenPoint _swallowedDownPoint;
    private nint _swallowedRightView;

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
        QueueRootWarmup(resume: true);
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
        // Adaptive cadence: 16ms (~60Hz) when any panel, hover candidate, or gesture is active; 80ms when idle.
        bool activeInteraction = _windows.Count > 0 || _hold != null || _headerDrag != null || _candidate != null || _pendingDesktopPress != null;
        var desiredInterval = activeInteraction ? TimeSpan.FromMilliseconds(16) : TimeSpan.FromMilliseconds(80);
        if (_timer.Interval != desiredInterval) _timer.Interval = desiredInterval;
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
            if (_session.Visibility == SessionVisibility.Visible && !GestureArmed
                && currentForeground != 0 && currentForeground != _foregroundAtOpen
                && Native.IsForegroundExternalApp())
            {
                if (!Pinned && now - _lastOpenedAt > 400)
                {
                    _hooks.ResetKeyStates();
                    Dismiss(suppressHoverAtRoot: false);
                    return;
                }
                ReleaseDesktopLayer();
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
                    candidate.CancelRead();
                    candidate.Since = now;
                }
                else AdvanceHover(candidate, cursor, now);
            }

            // Optional auto-hide (off by default; user-configurable in Settings).
            EvaluateAutoHideAt(cursor, now);
        }
        catch (Exception error) { Paths.Log("Polling: " + error); Report(I18n.T("status.expandFailed")); }
    }

    private void AdvanceHover(PanelCandidate candidate, ScreenPoint cursor, long now)
    {
        if (!ReferenceEquals(_candidate, candidate)) return;
        if (!candidate.Parent.IsVisible || !candidate.Anchor.Contains(cursor))
        {
            _candidate = null;
            return;
        }
        long elapsed = now - candidate.Since;
        int dwell = _preferences.HoverMilliseconds;
        if (elapsed < dwell)
        {
            // Only read after a deliberate pause. Crossing rows and scrolling don't
            // launch a new enumeration per item. OpenChild still validates on commit.
            if (elapsed >= Math.Max(75, dwell - Math.Min(150, dwell / 2)))
                candidate.StartRead(this);
            return;
        }
        var read = candidate.TakeRead();
        var prepared = candidate.Prepared;
        candidate.Prepared = null;
        _candidate = null;
        OpenChild(candidate.Parent, candidate.Entry.NavigablePath, candidate.Anchor, ExpandDirection.Right, false,
            candidate.Entry.FullPath, read, prepared);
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
                    OpenRoot(hit.Path, hit.IconBounds, ExpandDirection.Right, false, hitBounds: hit.Bounds, fromDesktop: true);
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
        OpenRoot(hit.Path, hit.IconBounds, direction, true, hitBounds: hit.Bounds, fromDesktop: true, gestureId: right ? press.Generation : 0);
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
        OpenRoot(hold.Path, hold.Anchor, ExpandDirection.Right, false, prefetched: prefetch, hitBounds: hold.HitBounds, fromDesktop: true);
        Report(I18n.F("status.middleExpandedFolder", Paths.DisplayName(hold.Path)));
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
}
