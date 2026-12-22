using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;
using FolderTrail.Core;

namespace FolderTrail;

internal sealed partial class BrowserController
{
    // Timings cover controller request to WPF readiness, excluding deliberate gesture
    // and hover dwell. The same two directories are used for every visit in both views.
    private async Task RunSpeedChecksAsync(Action<string, bool> check, Action<object> record)
    {
        var original = _preferences;
        var anchor = new ScreenRect(280, 240, 48, 48);
        var root = Path.Combine(Paths.DemoRoot, "latency-" + Guid.NewGuid().ToString("N"));
        var child = Path.Combine(root, "01 Samples");
        Directory.CreateDirectory(child);
        try
        {
            for (int i = 0; i < 240; i++)
            {
                File.WriteAllText(Path.Combine(child, $"Note {i:D3}.txt"), "check");
                if (i < 24) File.WriteAllText(Path.Combine(root, $"Plan {i:D2}.txt"), "check");
            }
            _checkingStandby = true;
            foreach (bool grid in new[] { false, true })
            {
                var settings = original.Copy();
                settings.Grid = grid;
                settings.Animations = true;
                settings.HoverMilliseconds = 300;
                Configure(settings);
                QueueRootWarmup();
                await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                for (int visit = 0; visit < 7; visit++)
                {
                    var read = FolderPrefetch.Start(root, settings);
                    var hold = new Hold { Path = root, Armed = true, Prefetch = read };
                    _hold = hold;
                    PrepareGestureRoot(hold);
                    await Task.Delay(160);
                    _hold = null;
                    bool rootPrefetched = read.Task.IsCompletedSuccessfully;
                    var reserved = _standbyRoot!;
                    double? rootRenderMs = null;
                    var timer = new Stopwatch();
                    void Presented(object? sender, EventArgs e) => rootRenderMs ??= timer.Elapsed.TotalMilliseconds;
                    reserved.ContentRendered += Presented;
                    timer.Start();
                    OpenRoot(root, anchor, ExpandDirection.Right, true, prefetched: read, fromDesktop: true);
                    double rootCallMs = timer.Elapsed.TotalMilliseconds;
                    var panel = _windows.Single();
                    await panel.Ready.WaitAsync(TimeSpan.FromSeconds(5));
                    double rootReadyMs = timer.Elapsed.TotalMilliseconds;
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    reserved.ContentRendered -= Presented;
                    check($"grid={grid} visit={visit} root ready", panel == reserved && panel.EntryCount == 25
                        && panel.IsContentInteractive && rootRenderMs != null);
                    await Task.Delay(250);
                    var row = panel.ItemBounds(child)!.Value;
                    long start = Environment.TickCount64;
                    var hover = new PanelCandidate(panel, panel.EntryFor(child)!, row, start);
                    _candidate = hover;
                    await Task.Delay(165);
                    AdvanceHover(hover, row.Center, start + 165);
                    check($"grid={grid} visit={visit} hover threshold preserved", _windows.Count == 1);
                    await Task.Delay(135);
                    timer.Restart();
                    AdvanceHover(hover, row.Center, start + 300);
                    double childCallMs = timer.Elapsed.TotalMilliseconds;
                    var next = _windows[1];
                    bool readyAtShow = next.IsContentInteractive;
                    await next.Ready.WaitAsync(TimeSpan.FromSeconds(5));
                    double childReadyMs = timer.Elapsed.TotalMilliseconds;
                    await Task.Delay(300);
                    check($"grid={grid} visit={visit} child ready", next.IsContentInteractive && next.EntryCount == 240
                        && panel.BranchHighlighted(child) && next.HasPresentedContent);
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    timer.Restart();
                    for (int i = 0; i < 32; i++) RefreshBranchHighlights();
                    double highlightMs = timer.Elapsed.TotalMilliseconds / 32;
                    long highlightBytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 32;
                    var probe = Stopwatch.StartNew();
                    if (!AccessPolicy.Allows(child)) throw new InvalidOperationException("Missing fixture");
                    double policyMs = probe.Elapsed.TotalMilliseconds;
                    record(new { grid, visit, rootCallMs, rootReadyMs, rootRenderMs, rootPrefetched, policyMs, childCallMs,
                        childReadyMs, readyAtShow, highlightMs, highlightBytes });
                    Dismiss(immediate: true);
                    await Dispatcher.Yield(DispatcherPriority.SystemIdle);
                }
            }
        }
        finally
        {
            _hold?.Prefetch?.Cancel();
            _hold = null;
            _checkingStandby = false;
            Dismiss(immediate: true);
            DiscardStandby();
            Configure(original);
            FileOperations.DeleteJournalDirectory(root, Paths.DemoRoot);
        }
    }
}
