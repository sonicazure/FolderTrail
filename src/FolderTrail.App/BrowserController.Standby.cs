using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace FolderTrail;

internal sealed partial class BrowserController
{
    private PanelWindow? _standbyRoot;
    private bool _warmupQueued;
    private bool _rootShown;
    private bool _checkingStandby;
    private bool StandbyEnabled => !_disposed && ((!_checking && Paths.CheckBase == null) || _checkingStandby)
        && !_sessionLocked && !_powerSuspended && !_desktopHoverPaused;
    private bool CanWarmRoot => StandbyEnabled && _windows.Count == 0 && _pendingDesktopPress == null
        && _hold == null && _headerDrag == null && !InteractionPaused;

    private void DiscardStandby()
    {
        var old = _standbyRoot;
        _standbyRoot = null;
        if (old != null)
        {
            old.Closed -= RootClosed;
            old.ForceCloseImmediately();
        }
    }

    // No polling, directory I/O, animation tracks or recurring timer while parked.
    private void QueueRootWarmup(bool resume = false)
    {
        if (!StandbyEnabled || _warmupQueued || (!resume && _standbyRoot != null)) return;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || dispatcher.HasShutdownStarted) return;
        _warmupQueued = true;
        dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(async () =>
        {
            _warmupQueued = false;
            if (!CanWarmRoot || dispatcher.HasShutdownStarted) return;
            try
            {
                if (_standbyRoot == null)
                {
                    if (!_rootShown) _ = Task.Run(ShellIcons.WarmFileIcon);
                    _standbyRoot = new PanelWindow(this, _preferences, 0, new(), initiallyElevated: true);
                    _standbyRoot.PrepareHiddenPanel();
                }
                if (!_rootShown)
                {
                    var panel = _standbyRoot;
                    // Separate HWND creation and the first layout so input can run between them.
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    if (!CanWarmRoot || dispatcher.HasShutdownStarted || _rootShown || panel != _standbyRoot) return;
                    panel.WarmRootLayout(firstShow: true);
                    _rootShown = true;
                }
                else if (resume) _standbyRoot.WarmRootLayout();
            }
            catch (Exception error)
            {
                DiscardStandby();
                Paths.Log("Root warm-up: " + error.Message);
            }
        }));
    }

    private void PrepareGestureRoot(Hold hold)
    {
        if (!StandbyEnabled || _standbyRoot is not { } panel || hold.Parent != null || hold.Error != null) return;
        // Let input and the first gesture frame run before touching the hidden title.
        panel.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
        {
            bool Current() => ReferenceEquals(_hold, hold) && ReferenceEquals(_standbyRoot, panel) && !_holdFinishQueued;
            if (!Current()) return;
            try
            {
                panel.PrepareRootTitle(hold.Path);
                if (hold.Prefetch is { } read && await read.Task is { } rows && Current()
                    && read.IsFreshFor(hold.Path, _preferences))
                    await panel.StageRowsAsync(rows, Current);
            }
            catch (Exception error)
            {
                if (ReferenceEquals(_standbyRoot, panel)) DiscardStandby();
                Paths.Log("Root gesture preparation: " + error.Message);
            }
        }));
    }

    private async Task PrepareHoverPanelAsync(PanelCandidate hover, FolderPrefetch read)
    {
        bool Current() => ReferenceEquals(hover, _candidate) && hover.Owns(read)
            && !_disposed && !InteractionPaused && hover.Parent.IsVisible;
        try
        {
            if (await read.Task is not { } rows || !Current()) return;
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!Current() || Environment.TickCount64 - hover.Since >= _preferences.HoverMilliseconds - 40
                || !read.IsFreshFor(hover.Entry.NavigablePath, _preferences)) return;
            var panel = new PanelWindow(this, _preferences, hover.Parent.Level + 1,
                new() { Path = hover.Entry.NavigablePath }, initiallyElevated: true);
            hover.Prepared = panel;
            panel.PrepareHiddenPanel();
            await panel.StageRowsAsync(rows, Current);
        }
        catch (Exception error)
        {
            if (hover.Owns(read)) hover.DiscardPanel();
            Paths.Log("Hover preparation: " + error.Message);
        }
    }

    internal bool TryRetainRoot(PanelWindow panel, nint previousBits)
    {
        if (!StandbyEnabled || _windows.Count != 0 || _standbyRoot != null || _hold != null
            || _pendingDesktopPress != null || !panel.UsesPreferences(_preferences)) return false;
        try
        {
            if (!panel.ParkRoot(previousBits)) return false;
            _standbyRoot = panel;
            return true;
        }
        catch (Exception error)
        {
            Paths.Log("Root standby: " + error.Message);
            return false;
        }
    }

    private void RootClosed(object? sender, EventArgs args)
    {
        if (ReferenceEquals(sender, _standbyRoot)) _standbyRoot = null;
        QueueRootWarmup();
    }
}
