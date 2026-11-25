using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;
using System.Windows.Threading;
using FolderTrail.Core;

namespace FolderTrail;

internal sealed record DesktopHit(string Path, ScreenRect Bounds, ScreenRect IconBounds, string? Error = null);
internal sealed record FolderTarget(string Path, string? Error = null);

/// <summary>
/// Dedicated STA thread runner with timeout circuit-breaker and automatic thread recycling.
/// If a cross-process Shell/MSAA/UIA COM call ever hangs inside explorer.exe, the timed-out
/// thread is abandoned cleanly and replaced with a fresh healthy STA thread on the next call.
/// </summary>
internal sealed class ResilientStaRunner
{
    private readonly string _name;
    private readonly object _gate = new();
    private Dispatcher? _dispatcher;
    private int _consecutiveTimeouts;

    internal ResilientStaRunner(string name) => _name = name;

    private Dispatcher GetOrCreateDispatcher()
    {
        lock (_gate)
        {
            if (_dispatcher != null && !_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
                return _dispatcher;
            _dispatcher = SpawnStaDispatcher(_name);
            return _dispatcher;
        }
    }

    private void RecycleDispatcher(Dispatcher stale)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_dispatcher, stale))
            {
                _dispatcher = null;
            }
        }
        try { stale.BeginInvokeShutdown(DispatcherPriority.Background); } catch { }
    }

    private static Dispatcher SpawnStaDispatcher(string name)
    {
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        {
            IsBackground = true,
            Name = name
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    internal void WarmUpBackground()
    {
        Task.Run(() =>
        {
            try { _ = GetOrCreateDispatcher(); }
            catch { }
        });
    }

    internal async Task<(bool TimedOut, T? Value)> RunWithTimeoutAsync<T>(Func<T> action, int timeoutMs)
    {
        var dispatcher = GetOrCreateDispatcher();
        Task<T> work;
        try
        {
            work = dispatcher.InvokeAsync(action).Task;
        }
        catch (Exception error)
        {
            Paths.Log($"{_name} dispatch failed: {error.Message}");
            RecycleDispatcher(dispatcher);
            return (false, default);
        }

        if (timeoutMs <= 0)
        {
            try { return (false, await work); }
            catch (Exception error)
            {
                Paths.Log($"{_name} execution failed: {error.Message}");
                return (false, default);
            }
        }

        var delay = Task.Delay(timeoutMs);
        var finished = await Task.WhenAny(work, delay);
        if (ReferenceEquals(finished, work))
        {
            Interlocked.Exchange(ref _consecutiveTimeouts, 0);
            try { return (false, await work); }
            catch (Exception error)
            {
                Paths.Log($"{_name} execution failed: {error.Message}");
                return (false, default);
            }
        }

        int count = Interlocked.Increment(ref _consecutiveTimeouts);
        Paths.Log($"{_name} timed out after {timeoutMs}ms (streak={count}); recycling STA probe thread.");
        RecycleDispatcher(dispatcher);
        return (true, default);
    }
}

internal static class DesktopResolver
{
    private const uint ObjIdClient = 0xFFFFFFFCu;
    private const int RoleSystemListItem = 0x22;
    private static readonly Guid AccessibleIid = new("618736e0-3c3d-11cf-810c-00aa00389b71");
    private static readonly ResilientStaRunner DesktopProbeRunner = new("FolderTrail DesktopProbe");

    private enum MsaaOutcome { HitItem, EmptySpace, Failed }

    internal static void WarmUp() => DesktopProbeRunner.WarmUpBackground();

    internal static Task<(bool TimedOut, DesktopHit? Hit)> ResolveWithTimeoutAsync(ScreenPoint point, int timeoutMs = 350, nint knownListView = 0)
    {
        // Run MSAA COM on a dedicated recyclable STA thread (oleacc.dll's native apartment model) to prevent MTA proxy leaks/stalls.
        return DesktopProbeRunner.RunWithTimeoutAsync(() => Resolve(point, knownListView), timeoutMs);
    }

    internal static async Task<DesktopHit?> ResolveAsync(ScreenPoint point)
        => (await ResolveWithTimeoutAsync(point, 350)).Hit;

    internal static ScreenRect ComputeIconAnchor(ScreenRect itemBounds, double scale)
    {
        // Windows desktop SysListView32 column width is roughly (iconSize + 28 DIP) for horizontal label padding,
        // while selected multi-line filenames expand itemBounds.Height downward.
        // Subtracting 28 DIP accurately locks onto 32/48/96 DIP icons and aligns the visual center onto the yellow folder glyph.
        double s = Math.Max(1.0, scale);
        double side = Math.Clamp(itemBounds.Width - 28.0 * s, 32.0 * s, 96.0 * s);
        double topPad = 1.5 * s;
        double height = Math.Min(side, Math.Max(24.0 * s, itemBounds.Height - topPad));
        return new ScreenRect(itemBounds.Center.X - side / 2.0, itemBounds.Y + topPad, side, height);
    }

    internal static DesktopHit? Resolve(ScreenPoint point, nint knownListView = 0)
    {
        nint listView = Native.DesktopListViewAt(point);
        if (listView == 0) listView = knownListView;
        if (listView == 0) return null;

        var outcome = TryHitListViewMsaa(listView, point, out string? name, out ScreenRect rect);
        if (outcome == MsaaOutcome.HitItem && !string.IsNullOrWhiteSpace(name))
        {
            var target = ResolveName(name);
            if (target == null) return null;
            var iconBounds = ComputeIconAnchor(rect, Native.ScaleForPoint(rect.Center));
            return new(target.Path, rect, iconBounds, target.Error);
        }
        if (outcome == MsaaOutcome.EmptySpace) return null;

        // Fallback only when MSAA returned an unexpected COM state or error.
        return ResolveViaUiaFallback(point);
    }

    private static bool TryExtractChildItem(IAccessible acc, object? hit, out string? name, out ScreenRect bounds)
    {
        name = null;
        bounds = default;
        if (hit is IAccessible childAcc)
        {
            try
            {
                if (!IsListItemRole(childAcc.get_accRole(0))) return false;
                name = childAcc.get_accName(0);
                childAcc.accLocation(out int l, out int t, out int w, out int h, 0);
                if (!string.IsNullOrWhiteSpace(name) && w > 0 && h > 0)
                {
                    bounds = new(l, t, w, h);
                    return true;
                }
                return false;
            }
            finally { Marshal.ReleaseComObject(childAcc); }
        }
        if (hit is int childId && childId > 0)
        {
            if (!IsListItemRole(acc.get_accRole(childId))) return false;
            name = acc.get_accName(childId);
            acc.accLocation(out int l, out int t, out int w, out int h, childId);
            if (!string.IsNullOrWhiteSpace(name) && w > 0 && h > 0)
            {
                bounds = new(l, t, w, h);
                return true;
            }
        }
        return false;
    }

    private static MsaaOutcome TryHitListViewMsaa(nint listView, ScreenPoint point, out string? name, out ScreenRect bounds)
    {
        name = null;
        bounds = default;
        IAccessible? acc = null;
        try
        {
            var iid = AccessibleIid;
            if (AccessibleObjectFromWindow(listView, ObjIdClient, ref iid, out acc) != 0 || acc == null)
                return MsaaOutcome.Failed;

            int px = (int)Math.Round(point.X);
            int py = (int)Math.Round(point.Y);
            object? hit = acc.accHitTest(px, py);
            if (TryExtractChildItem(acc, hit, out name, out bounds))
                return MsaaOutcome.HitItem;

            // SysListView32's accHitTest returns CHILDID_SELF (0) on narrow margins beside the text label inside an item's
            // own bounding box, whereas Windows right-drag still grabs the item. Probe nearby offsets and accept ONLY if
            // the original press point lies strictly inside the resolved item's accLocation rectangle.
            if (hit == null || hit is int { } cid && cid == 0)
            {
                int step = Math.Max(10, (int)Math.Round(18 * Native.ScaleForPoint(point)));
                ReadOnlySpan<(int Dx, int Dy)> probes = [(0, -step), (step, 0), (-step, 0), (0, -step * 2)];
                foreach (var (dx, dy) in probes)
                {
                    object? near = acc.accHitTest(px + dx, py + dy);
                    if (TryExtractChildItem(acc, near, out string? nearName, out var nearBounds) && nearBounds.Contains(point))
                    {
                        name = nearName;
                        bounds = nearBounds;
                        return MsaaOutcome.HitItem;
                    }
                }
                return MsaaOutcome.EmptySpace;
            }

            return MsaaOutcome.Failed;
        }
        catch (Exception error)
        {
            Paths.Log("Desktop MSAA hit: " + error.Message);
            return MsaaOutcome.Failed;
        }
        finally
        {
            if (acc != null)
            {
                try { Marshal.ReleaseComObject(acc); } catch { }
            }
        }
    }

    private static bool IsListItemRole(object? role)
        => role is int value && value == RoleSystemListItem;

    private static DesktopHit? ResolveViaUiaFallback(ScreenPoint point)
    {
        if (!Native.IsDesktop(point)) return null;
        try
        {
            AutomationElement? element = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
            for (int index = 0; index < 5 && element != null; index++)
            {
                if (element.Current.ControlType == ControlType.ListItem)
                {
                    string name = element.Current.Name;
                    var target = ResolveName(name);
                    if (target == null) return null;
                    var rect = element.Current.BoundingRectangle;
                    if (rect.IsEmpty) return null;
                    var bounds = new ScreenRect(rect.X, rect.Y, rect.Width, rect.Height);
                    var iconBounds = ComputeIconAnchor(bounds, Native.ScaleForPoint(bounds.Center));
                    return new(target.Path, bounds, iconBounds, target.Error);
                }
                element = TreeWalker.ControlViewWalker.GetParent(element);
            }
        }
        catch (Exception error) { Paths.Log("Desktop hit: " + error.Message); }
        return null;
    }

    private static FolderTarget? ResolveName(string name, bool forDrop = false)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        string trimmed = name.Trim();
        foreach (string desktop in new[] { Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory) })
        {
            if (string.IsNullOrWhiteSpace(desktop)) continue;
            string directory = Path.Combine(desktop, trimmed);
            if (Directory.Exists(directory))
            {
                bool inspect = forDrop ? AccessPolicy.IsPlainLocalPath(directory) : AccessPolicy.Allows(directory);
                if (inspect) return new(Path.GetFullPath(directory));
                if (forDrop || !AccessPolicy.Current.TestOnly)
                {
                    string message = AccessPolicy.IsCloudPlaceholder(directory)
                        ? I18n.T("error.cloudDirNotSynced")
                        : I18n.T("error.localOnly");
                    return new(directory, message);
                }
                continue;
            }
            string link = trimmed.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && File.Exists(directory)
                ? directory
                : directory + ".lnk";
            if (!File.Exists(link)) continue;
            var target = ResolveShortcut(link, forDrop);
            if (target != null) return target;
        }
        return null;
    }

    internal static FolderTarget? ResolveShortcut(string link, bool forDrop = false)
    {
        if (!ShellLinks.TryRead(link, out var shortcut))
            return AccessPolicy.Current.TestOnly && !Demo.IsAllowed(link) ? null : new(link, I18n.T("error.shortcutUnreadable"));

        string target = shortcut.TargetPath;
        if (string.IsNullOrWhiteSpace(target) || !Path.IsPathFullyQualified(target)) return null;
        try { target = Path.GetFullPath(target); }
        catch (Exception error) when (error is IOException or ArgumentException) { return null; }

        if (!forDrop && AccessPolicy.Current.TestOnly && !Demo.IsAllowed(target)) return null;

        // Reject remote shares, symlinks/junctions and unhydrated cloud folders before probing children.
        if (!AccessPolicy.IsPlainLocalPath(target))
        {
            if (AccessPolicy.IsCloudPlaceholder(target))
                return new(target, I18n.T("error.cloudDirNotSynced"));
            return new(target, I18n.T("error.localExpandOnly"));
        }
        if (Directory.Exists(target)) return new(target);
        if (File.Exists(target)) return null;
        return new(target, I18n.T("error.shortcutNoFolderTarget"));
    }

    internal static string? DropTarget(ScreenPoint point)
    {
        nint listView = Native.DesktopListViewAt(point);
        if (listView == 0) return null;
        var outcome = TryHitListViewMsaa(listView, point, out string? name, out _);
        if (outcome == MsaaOutcome.HitItem && !string.IsNullOrWhiteSpace(name))
        {
            var resolved = ResolveName(name, true);
            return resolved is { Error: null } ? resolved.Path : null;
        }
        if (outcome == MsaaOutcome.EmptySpace)
            return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        try
        {
            AutomationElement? element = AutomationElement.FromPoint(new System.Windows.Point(point.X, point.Y));
            for (int index = 0; index < 5 && element != null; index++)
            {
                if (element.Current.ControlType == ControlType.ListItem)
                {
                    var resolved = ResolveName(element.Current.Name, true);
                    return resolved is { Error: null } ? resolved.Path : null;
                }
                element = TreeWalker.ControlViewWalker.GetParent(element);
            }
            return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }
        catch (Exception error) { Paths.Log("Desktop drop target: " + error.Message); return null; }
    }

    [DllImport("oleacc.dll")]
    private static extern int AccessibleObjectFromWindow(nint hwnd, uint dwId, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IAccessible? ppvObject);

    [ComImport, Guid("618736e0-3c3d-11cf-810c-00aa00389b71"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface IAccessible
    {
        object? accParent { get; }
        int accChildCount { get; }
        object? get_accChild(object varChild);
        string? get_accName(object varChild);
        string? get_accValue(object varChild);
        string? get_accDescription(object varChild);
        object? get_accRole(object varChild);
        object? get_accState(object varChild);
        string? get_accHelp(object varChild);
        int get_accHelpTopic(out string? pszHelpFile, object varChild);
        string? get_accKeyboardShortcut(object varChild);
        object? accFocus { get; }
        object? accSelection { get; }
        string? get_accDefaultAction(object varChild);
        void accSelect(int flagsSelect, object varChild);
        void accLocation(out int pxLeft, out int pyTop, out int pcxWidth, out int pcyHeight, object varChild);
        object? accNavigate(int navDir, object varStart);
        object? accHitTest(int xLeft, int yTop);
    }
}
