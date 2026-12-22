using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using FolderTrail.Core;
using ExpandDirection = FolderTrail.Core.ExpandDirection;

namespace FolderTrail;

internal sealed partial class BrowserController
{
    private async Task RunStandbyChecksAsync(Action<string, bool> check, Action<object> record)
    {
        var original = _preferences;
        var anchor = new ScreenRect(300, 240, 48, 48);
        var fixture = Path.Combine(Paths.DemoRoot, "standby-" + Guid.NewGuid().ToString("N"));
        var first = Path.Combine(fixture, "A");
        var second = Path.Combine(fixture, "Second folder");
        Directory.CreateDirectory(first);
        Directory.CreateDirectory(second);
        File.WriteAllText(Path.Combine(first, "first.txt"), "first");
        File.WriteAllText(Path.Combine(second, "second.txt"), "second");
        _checkingStandby = true;
        try
        {
            foreach (bool grid in new[] { false, true })
            {
                var settings = original.Copy();
                settings.Grid = grid;
                settings.Animations = true;
                settings.HoverMilliseconds = 1000;
                Configure(settings);
                QueueRootWarmup();
                QueueRootWarmup(resume: true);
                await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                var prepared = _standbyRoot!;
                check($"grid={grid}: one hidden root, no directory read, watcher or active session",
                    prepared is { StandbyIsClean: true } && !prepared.ReadStarted.IsCompleted && _windows.Count == 0
                    && !prepared.HasPresentedContent && new WindowInteropHelper(prepared).Handle != 0
                    && Application.Current.Windows.OfType<PanelWindow>().Count() == 1);
                var hwnd = new WindowInteropHelper(prepared).Handle;
                QueueRootWarmup(resume: true);
                await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                check($"grid={grid}: resume reuses the clean hidden handle",
                    _standbyRoot == prepared && prepared.StandbyIsClean && new WindowInteropHelper(prepared).Handle == hwnd);

                var cancelled = new Hold { Path = second, Armed = true };
                _hold = cancelled;
                PrepareGestureRoot(cancelled);
                _hold = null;
                await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                check($"grid={grid}: cancelled preparation leaves no bound folder", prepared.StandbyIsClean && !prepared.Title.Contains("Second folder"));
                cancelled.Prefetch = FolderPrefetch.Start(second, settings);
                await cancelled.Prefetch.Task.WaitAsync(TimeSpan.FromSeconds(5));
                _hold = cancelled;
                PrepareGestureRoot(cancelled);
                await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                check($"grid={grid}: staged rows stay hidden and do not start a second read",
                    !prepared.IsVisible && prepared.FilteredCount == 1 && !prepared.ReadStarted.IsCompleted);
                CancelGesture();
                await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                check($"grid={grid}: cancelling a prepared drag clears the hidden title and rows",
                    prepared.StandbyIsClean && !prepared.Title.Contains("Second folder"));

                for (int visit = 0; visit < 3; visit++)
                {
                    bool idle = !grid && visit == 1 && Environment.GetCommandLineArgs().Contains("--idle-check");
                    if (idle)
                    {
                        using var process = Process.GetCurrentProcess();
                        var cpu = process.TotalProcessorTime;
                        long memory = process.PrivateMemorySize64;
                        int handles = process.HandleCount;
                        var interval = Stopwatch.StartNew();
                        await Task.Delay(TimeSpan.FromSeconds(65));
                        process.Refresh();
                        record(new { idleSeconds = interval.Elapsed.TotalSeconds, cpuMs = (process.TotalProcessorTime - cpu).TotalMilliseconds,
                            privateBytesDelta = process.PrivateMemorySize64 - memory, handleDelta = process.HandleCount - handles });
                        check("idle standby keeps the same clean hidden root", _standbyRoot is { StandbyIsClean: true }
                            && (!SystemParameters.ClientAreaAnimation || _standbyRoot == prepared));
                    }
                    string path = visit == 1 ? second : first;
                    var prefetch = FolderPrefetch.Start(path, settings);
                    await prefetch.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    var hold = new Hold { Path = path, Armed = true };
                    _hold = hold;
                    PrepareGestureRoot(hold);
                    await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                    _hold = null;
                    var reserved = _standbyRoot!;
                    check($"grid={grid} visit={visit}: gesture title is prepared without loading rows",
                        reserved is { StandbyIsClean: true } && reserved.Title.Contains(Path.GetFileName(path)));
                    var watch = new Stopwatch();
                    double? renderedMs = null;
                    void OnRendered(object? sender, EventArgs args) => renderedMs ??= watch.Elapsed.TotalMilliseconds;
                    reserved.ContentRendered += OnRendered;
                    watch.Start();
                    OpenRoot(path, anchor, ExpandDirection.Right, true, prefetched: prefetch, fromDesktop: true, gestureId: 8000 + visit);
                    double showMs = watch.Elapsed.TotalMilliseconds;
                    var panel = _windows.Single();
                    check($"grid={grid} visit={visit}: standby is consumed once, with current rows, input and opening motion",
                        panel == reserved && _standbyRoot == null && panel.IsHitTestVisible && panel.IsContentInteractive
                        && !Native.IsPassiveOverlay(new WindowInteropHelper(panel).Handle)
                        && panel.IsOpeningSlideActive == SystemParameters.ClientAreaAnimation
                        && panel.EntryNames.SequenceEqual([visit == 1 ? "second.txt" : "first.txt"]));
                    await panel.Ready.WaitAsync(TimeSpan.FromSeconds(5));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    reserved.ContentRendered -= OnRendered;
                    record(new { grid, visit, idle, showMs, renderedMs, reused = visit > 0 && panel == prepared });
                    check($"grid={grid} visit={visit}: presentation, state and physical bounds belong to this visit",
                        renderedMs != null && panel.HasPresentedContent && panel.State == _session.Levels[0] && panel.State.Path == path
                        && panel.SelectedCount == 0 && !panel.HasFilter && panel.IsVisible
                        && Native.WorkArea(anchor.Center).Contains(panel.ScreenBounds.Center)
                        && Math.Abs(panel.ScreenBounds.Height - panel.LayoutSize.Height) <= 2);
                    await Task.Delay(settings.AnimationMilliseconds + 100);
                    await panel.ExactIconsFinished.WaitAsync(TimeSpan.FromSeconds(5));
                    string file = Path.Combine(path, visit == 1 ? "second.txt" : "first.txt");
                    check($"grid={grid} visit={visit}: type icon resolves to the cached frozen image after reveal",
                        ShellIcons.TryGetFileIcon(file, out var icon) && icon is { IsFrozen: true }
                        && ReferenceEquals(panel.EntryFor(file)?.Icon, icon));
                    if (visit == 2)
                    {
                        var entry = new FileEntry(second, Path.GetFileName(second), true, null);
                        long since = Environment.TickCount64;
                        var hover = new PanelCandidate(panel, entry, anchor, since);
                        _candidate = hover;
                        AdvanceHover(hover, anchor.Center, since + 30);
                        check($"grid={grid}: sweeping past a row does no speculative work", hover.Preparation == null);
                        AdvanceHover(hover, anchor.Center, since + 860);
                        await hover.Preparation!.WaitAsync(TimeSpan.FromSeconds(5));
                        var hidden = hover.Prepared;
                        check($"grid={grid}: stationary hover prepares only a hidden child",
                            _windows.Count == 1 && hidden is { IsVisible: false, FilteredCount: 1 } && !hidden.ReadStarted.IsCompleted);
                        CancelCandidate(panel);
                        check($"grid={grid}: leaving before dwell closes the hidden child", hover.Prepared == null
                            && _candidate == null && _windows.Count == 1 && new WindowInteropHelper(hidden!).Handle == 0);
                        panel.AppendFilterText("f");
                        panel.AppendFilterText("z");
                        check($"grid={grid}: incremental filter narrows the current result", panel.FilteredCount == 0);
                        panel.BackspaceFilter();
                        check($"grid={grid}: backspace restores a previously excluded row", panel.FilteredCount == 1);
                        panel.ClearFilter();
                        panel.AppendFilterText("first");
                        Dismiss();
                        await Task.Delay(260);
                        await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                        check($"grid={grid}: filtered panel was discarded and replaced cleanly",
                            _standbyRoot != panel && _standbyRoot is { StandbyIsClean: true });
                        break;
                    }
                    var ready = panel.Ready;
                    Dismiss();
                    await Task.Delay(260);
                    await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                    check($"grid={grid} visit={visit}: no active directory or old tasks remain in standby",
                        _standbyRoot is { StandbyIsClean: true } && _windows.Count == 0
                        && ready != _standbyRoot.Ready && !_standbyRoot.Ready.IsCompleted
                        && (!SystemParameters.ClientAreaAnimation || (_standbyRoot == panel
                            && new WindowInteropHelper(panel).Handle == hwnd)));
                }
                // A still-reading root must not be recycled, even if its result arrives after dismissal.
                var pending = _standbyRoot!;
                PanelWindow.CheckReadDelayMilliseconds = 500;
                OpenRoot(first, anchor, ExpandDirection.Down, true);
                await pending.ReadStarted.WaitAsync(TimeSpan.FromSeconds(5));
                check($"grid={grid}: unprefetched standby opens without stale or interactive rows",
                    _windows.Single() == pending && !pending.Ready.IsCompleted && !pending.IsContentInteractive && pending.EntryCount == 0);
                Dismiss(immediate: true);
                PanelWindow.CheckReadDelayMilliseconds = 0;
                await pending.ReadFinished.WaitAsync(TimeSpan.FromSeconds(5));
                await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                check($"grid={grid}: a cancelled read cannot rebind the replacement root",
                    pending.ReadCancelled && pending != _standbyRoot && _standbyRoot is { StandbyIsClean: true });
            }
        }
        finally
        {
            _hold = null;
            PanelWindow.CheckReadDelayMilliseconds = 0;
            _checkingStandby = false;
            Dismiss(immediate: true);
            DiscardStandby();
            Configure(original);
            FileOperations.DeleteJournalDirectory(fixture, Paths.DemoRoot);
        }
    }
}
