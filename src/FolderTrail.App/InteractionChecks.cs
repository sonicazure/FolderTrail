using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FolderTrail.Core;

namespace FolderTrail;

internal sealed partial class BrowserController
{
    internal async Task<bool> RunInteractionChecksAsync()
    {
        var checks = new List<object>();
        var performance = new List<object>();
        bool oldGestures = _preferences.DirectionGestures, oldGrid = _preferences.Grid;
        string oldTheme = Palette.Theme; string? error = null;
        _preferences.DirectionGestures = true;
        _checking = true;
        void Check(string name, bool condition) { checks.Add(new { name, passed = condition }); if (!condition) throw new InvalidOperationException(name); }
        try
        {
            if (Application.Current.MainWindow is LauncherWindow launcher)
            {
                string beforeConsoleTheme = Palette.Theme;
                double beforeWidth = launcher.Width, beforeHeight = launcher.Height;
                Palette.Theme = "Light"; await launcher.ExportPreviewAsync("console-light.png");
                Palette.Theme = "Dark"; await launcher.ExportPreviewAsync("console-dark.png");
                await launcher.ExportPreviewAsync("console-dark-settings.png", double.MaxValue);
                launcher.Width = launcher.MinWidth; launcher.Height = launcher.MinHeight;
                await launcher.ExportPreviewAsync("console-compact.png");
                Check("console footer actions stay visible in the minimum window", launcher.FooterFits);
                Check("console settings remain scrollable in the minimum window", launcher.SettingsScrolls);
                launcher.Width = beforeWidth; launcher.Height = beforeHeight;
                await launcher.ExportPreviewAsync("console-restored.png"); Palette.Theme = beforeConsoleTheme;
            }
            await RunOrderingChecksAsync(Check);
            foreach (bool grid in new[] { false, true })
            {
                _preferences.Grid = grid;
                Palette.Theme = "Light";
                await DemonstrateAsync(); await Task.Delay(250);
                Check($"{grid}: four real WPF levels load", _windows.Count == 4 && _windows.All(window => window.EntryCount > 20));
                Check($"{grid}: automated checks use background windows", _windows.All(window => !window.Topmost && !window.ShowActivated && !window.ShowInTaskbar));
                int levelsBeforeFileDrag = _windows.Count;
                BeginDrag();
                try { Check($"{grid}: Escape during a native file drag does not dismiss its directory chain", !Escape() && _windows.Count == levelsBeforeFileDrag); }
                finally { EndDrag(); }
                Check($"{grid}: active parent branch remains highlighted", _windows.Take(3).Select((window, index) => window.BranchHighlighted(_windows[index + 1].State.Path)).All(value => value));
                Check($"{grid}: windows remain within work area", _windows.All(window => Native.WorkArea(window.SourceRow.Center).Contains(window.ScreenBounds)));
                Check($"{grid}: every immediate source row remains clear", _windows.Skip(1).All(window => !window.ScreenBounds.Intersects(window.SourceRow)));
                var themeWindows = _windows.ToArray();
                Palette.Theme = "Dark"; await Task.Delay(40);
                Check($"{grid}: switching theme updates existing panels and scrollbars", _windows.All(window => window.CardColor == Color.FromRgb(36, 35, 33) && window.ScrollbarColor == Color.FromRgb(118, 107, 92)));
                Palette.Theme = "Light"; await Task.Delay(40);
                Check($"{grid}: switching theme keeps all window identities", _windows.SequenceEqual(themeWindows) && _windows.All(window => window.CardColor == Color.FromRgb(255, 254, 251) && window.ScrollbarColor == Color.FromRgb(205, 189, 165)));
                var tooltipStyle = PanelStyles.Tooltip();
                var tooltipTemplate = (DataTemplate)tooltipStyle.Setters.OfType<Setter>().Single(setter => setter.Property == System.Windows.Controls.ContentControl.ContentTemplateProperty).Value;
                var tooltipText = (System.Windows.Controls.TextBlock)tooltipTemplate.LoadContent();
                string fullName = new string('长', 251) + ".txt"; tooltipText.DataContext = fullName;
                await Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.DataBind);
                tooltipText.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Check($"{grid}: maximum length filename hint wraps without truncating text ({tooltipText.Text.Length}, {tooltipText.DesiredSize})", tooltipText.Text == fullName && tooltipText.DesiredSize.Width <= 330 && tooltipText.DesiredSize.Height > 30);
                var deepest = _windows[^1];
                if (grid) Check("grid retains exactly four columns with its scrollbar visible", deepest.FirstRowColumns == 4);
                string selected = Directory.GetFiles(deepest.State.Path).Order(StringComparer.OrdinalIgnoreCase).First();
                deepest.SetCheckSelection(selected, grid ? 70 : 5);
                await Task.Delay(100); deepest.CaptureState();
                double offset = deepest.State.ScrollOffset;
                Check($"{grid}: populated viewport actually scrolls", offset > 0);
                var before = CaptureViews(); TemporarilyHide();
                Check($"{grid}: opening phase hides all windows", _windows.All(window => !window.IsVisible));
                OpenRoot(Paths.DemoRoot, _rootAnchor, ExpandDirection.Right, false); await Task.Delay(250);
                Check($"{grid}: restore retains selection and scroll", _windows.Count == 4 && _windows[^1].State.ScrollOffset == offset && _windows[^1].State.SelectedPaths.Contains(selected));
                var parent = _windows[2]; string path = _windows[3].State.Path;
                var row = parent.ItemBounds(path)!.Value; var point = parent.IconCenterFor(path)!.Value;
                BeginHold(parent, new FileEntry(path, Path.GetFileName(path), true, null), row, point, point); ArmHold(_hold!);
                UpdateHold(new(point.X + 22 * Native.Scale, point.Y)); await _windows[3].Ready; await Task.Delay(30);
                Check($"{grid}: armed drag directs an existing level right", _session.Levels[3].Direction == ExpandDirection.Right && _session.Levels[3].ManualDirection);
                UpdateHold(new(point.X - 22 * Native.Scale, point.Y));
                Check($"{grid}: crossing source icon reverses live direction", _session.Levels[3].Direction == ExpandDirection.Left);
                UpdateHold(new(point.X, point.Y - 22 * Native.Scale));
                Check($"{grid}: short drag above icon expands upward", _session.Levels[3].Direction == ExpandDirection.Up);
                UpdateHold(new(point.X, point.Y + 22 * Native.Scale));
                Check($"{grid}: short drag below icon expands downward", _session.Levels[3].Direction == ExpandDirection.Down);
                Check($"{grid}: escape cancels gesture", Escape());
                foreach (var window in _windows.ToArray()) await window.Ready;
                await Task.Delay(250);
                Check($"{grid}: canceled gesture preserves prior chain and state", _windows.Count == before.Count && _windows[^1].State.ScrollOffset == offset && _windows[^1].State.SelectedPaths.Contains(selected));
                string undoFixtureName = "99 手势撤销记录 " + Guid.NewGuid().ToString("N");
                string undoFixture = Path.Combine(Paths.DemoRoot, undoFixtureName);
                try
                {
                    await _files.ExecuteAsync([new(FileAction.NewFolder, Paths.DemoRoot, Name: undoFixtureName)], 0);
                    Check($"{grid}: gesture fixture has an undo record", _files.UndoCount == 1 && Directory.Exists(undoFixture));
                    var preferencesBeforeTuning = _preferences;
                    var windowsBeforeTuning = _windows.ToArray();
                    var tuning = _preferences.Copy(); tuning.HoverMilliseconds = tuning.HoverMilliseconds == 2000 ? 1999 : tuning.HoverMilliseconds + 1; tuning.Theme = Palette.Theme;
                    Check($"{grid}: tuning hover timing preserves live levels", Configure(tuning) && _windows.SequenceEqual(windowsBeforeTuning) && _windows[^1].State.ScrollOffset == offset);
                    Check($"{grid}: tuning hover timing preserves scoped undo", _files.UndoCount == 1 && Directory.Exists(undoFixture));
                    Configure(preferencesBeforeTuning); Palette.Theme = "Light";
                    var oldAnchor = _rootAnchor;
                    var rootPath = _session.Root;
                    var nextAnchor = new ScreenRect(oldAnchor.X + 100 * Native.Scale, oldAnchor.Y, oldAnchor.Width, oldAnchor.Height);
                    string nextRoot = Path.Combine(Paths.DemoRoot, "02 阅读与笔记");
                    _hold = new() { Path = nextRoot, Anchor = nextAnchor, Down = nextAnchor.Center, Last = nextAnchor.Center, Since = Environment.TickCount64 };
                    ArmHold(_hold, false);
                    UpdateHold(new(nextAnchor.Center.X + 22 * Native.Scale, nextAnchor.Center.Y));
                    await _windows[0].Ready;
                    Check($"{grid}: tentative desktop root keeps old undo history", FileOperations.Same(_session.Root, nextRoot) && _files.UndoCount == 1);
                    Check($"{grid}: desktop gesture escape is consumed", Escape());
                    foreach (var window in _windows.ToArray()) await window.Ready;
                    Check($"{grid}: canceled desktop gesture restores root anchor and chain", FileOperations.Same(_session.Root, rootPath) && _rootAnchor == oldAnchor && _windows.Count == 4 && _hoverSuppression == nextAnchor);
                    Check($"{grid}: canceled desktop gesture preserves undo", await _files.UndoAsync(0, _ => false) && !Directory.Exists(undoFixture));
                    await _files.ExecuteAsync([new(FileAction.NewFolder, Paths.DemoRoot, Name: undoFixtureName)], 0);
                    TemporarilyHide();
                    _hold = new() { Path = nextRoot, Anchor = nextAnchor, Down = nextAnchor.Center, Last = nextAnchor.Center, Since = Environment.TickCount64 };
                    ArmHold(_hold, false); UpdateHold(new(nextAnchor.Center.X + 22 * Native.Scale, nextAnchor.Center.Y));
                    await _windows[0].Ready; Escape();
                    foreach (var window in _windows.ToArray()) await window.Ready;
                    Check($"{grid}: canceled desktop gesture restores hidden state", _session.Visibility == SessionVisibility.TemporarilyHidden && _windows.All(window => !window.IsVisible) && _files.UndoCount == 1);
                    OpenRoot(rootPath!, oldAnchor, ExpandDirection.Right, false);
                    _hold = new() { Path = nextRoot, Anchor = nextAnchor, Down = nextAnchor.Center, Last = nextAnchor.Center, Since = Environment.TickCount64 };
                    ArmHold(_hold, false); UpdateHold(new(nextAnchor.Center.X + 22 * Native.Scale, nextAnchor.Center.Y));
                    await _windows[0].Ready; FinishHold(nextAnchor.Center);
                    await _files.DrainAsync();
                    Check($"{grid}: committed desktop root closes old history", FileOperations.Same(_session.Root, nextRoot) && _files.UndoCount == 0);
                    // Restore the original four-level scene for the sibling and preview checks.
                    _rootAnchor = oldAnchor; _session.Restore(before.Select(view => view.State).ToList()); CloseWindowsFrom(0);
                    foreach (var view in before) { var restored = CreateWindow(_windows.Count); restored.SourceRow = view.SourceRow; _windows.Add(restored); restored.Place(view.Bounds, view.ActualDirection); restored.Reveal(view.State.Direction); }
                    foreach (var window in _windows.ToArray()) await window.Ready;
                    RefreshBranchHighlights();
                }
                finally { if (Directory.Exists(undoFixture) && FileOperations.IsInside(undoFixture, Paths.DemoRoot)) Directory.Delete(undoFixture); }
                var watched = _windows[2]; int priorCount = watched.EntryCount;
                string menuFixture = Path.Combine(watched.State.Path, "99 菜单刷新 " + Guid.NewGuid().ToString("N") + ".txt");
                MenuOpened();
                try
                {
                    File.WriteAllText(menuFixture, "菜单关闭后才刷新，保留菜单对应的条目。");
                    await watched.ReloadAsync();
                    Check($"{grid}: open menu defers item replacement", watched.EntryCount == priorCount);
                }
                finally { MenuClosed(); }
                await watched.ReloadAsync();
                Check($"{grid}: closing menu resumes filesystem refresh", watched.EntryCount == priorCount + 1);
                File.Delete(menuFixture); await watched.ReloadAsync();
                _windows[^1].SetCheckSelection(selected, 0);
                foreach (var window in _windows.ToArray()) await window.ReloadAsync();
                await Task.Delay(_preferences.AnimationMilliseconds + 100);
                Check($"{grid}: all revealed panels finish fully opaque", _windows.All(window => window.Opacity >= .99));
                ExportPreview(grid ? "cascade-grid.png" : "cascade-list.png");
                Palette.Theme = "Dark"; await Task.Delay(60);
                ExportPreview(grid ? "cascade-grid-dark.png" : "cascade-list-dark.png");
                Palette.Theme = "Light";
                parent = _windows[2]; string sibling = Path.Combine(parent.State.Path, "02 第二轮材料");
                OpenChild(parent, sibling, parent.ItemBounds(sibling)!.Value, ExpandDirection.Up, true); await _windows[^1].Ready;
                Check($"{grid}: sibling replaces only final branch", _windows.Count == 4 && FileOperations.Same(_windows[^1].State.Path, sibling) && ReferenceEquals(parent, _windows[2]));
                await _windows[^1].ReloadAsync();
                Check($"{grid}: refresh preserves explicit direction", _session.Levels[^1].ManualDirection && _session.Levels[^1].Direction == ExpandDirection.Up);
                await Task.Delay(250);
                Check($"{grid}: escape closes the entire group", Escape() && _windows.Count == 0);
                OpenFromLauncher(); await _windows[0].Ready;
                Check($"{grid}: explicit close starts again at the first level", _windows.Count == 1 && _windows[0].State.SelectedPaths.Length == 0 && _windows[0].State.ScrollOffset == 0);
                var desktopDown = _rootAnchor.Center;
                _hold = new() { Path = Paths.DemoRoot, Anchor = _rootAnchor, Down = desktopDown, Last = desktopDown, Since = Environment.TickCount64 };
                UpdateHold(new(desktopDown.X + 2 * Native.Scale, desktopDown.Y));
                Check($"{grid}: a small ordinary desktop drag cancels the pending hold", _hold == null && !GestureArmed);
                Dismiss();
            }
            _preferences.Grid = false;
            for (int index = 0; index < 12; index++) { OpenFromLauncher(); await _windows[0].Ready; Dismiss(); }
            await Task.Delay(250);
            Check("rapid open close leaves no retired WPF panels", Application.Current.Windows.OfType<PanelWindow>().Count() == 0);
            OpenFromLauncher(); await _windows[0].Ready;
            string transient = Path.Combine(Paths.DemoRoot, "99 临时失效目录 " + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(transient);
            await _windows[0].ReloadAsync();
            // Place this temporary entry at a known visible anchor; the validity check concerns pruning.
            OpenChild(_windows[0], transient, _windows[0].CardBounds with { Height = 30 * Native.Scale }, ExpandDirection.Right, true); await _windows[^1].Ready;
            Directory.Delete(transient); CheckMissingDirectories();
            Check("removed child prunes only invalid descendants", _windows.Count == 1 && Directory.Exists(_windows[0].State.Path));
            string large = Path.Combine(Paths.DemoRoot, "99 性能自检 " + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(large);
            try
            {
                for (int index = 1; index <= 1000; index++) File.WriteAllText(Path.Combine(large, $"资料 {index:0000}.txt"), "性能测试资料");
                foreach (bool grid in new[] { false, true })
                {
                    Dismiss(); _preferences.Grid = grid; OpenFromLauncher(); await _windows[0].Ready;
                    var root = _windows[0]; var watch = Stopwatch.StartNew();
                    OpenChild(root, large, root.ItemBounds(large)!.Value, ExpandDirection.Right, false); var panel = _windows[^1]; await panel.Ready;
                    performance.Add(new { grid, items = panel.EntryCount, loadMilliseconds = watch.Elapsed.TotalMilliseconds });
                    Check($"{grid}: 1000 file directory loads without truncation", panel.EntryCount == 1000);
                    string last = panel.LastEntryPath; panel.SetCheckSelection(last, double.MaxValue); await Task.Delay(100); panel.CaptureState();
                    var lastBounds = panel.ItemBounds(last);
                    Check($"{grid}: final file can be reached by continuous scrolling", lastBounds != null && panel.CardBounds.Contains(lastBounds.Value));
                    int readDelayBeforeRefresh = PanelWindow.CheckReadDelayMilliseconds;
                    try
                    {
                        PanelWindow.CheckReadDelayMilliseconds = 2;
                        var refreshing = panel.ReloadAsync(); await Task.Delay(40);
                        string latestChoice = Directory.GetFiles(large).Order(StringComparer.OrdinalIgnoreCase).First();
                        double latestOffset = grid ? 70 : 5;
                        panel.SetCheckSelection(latestChoice, latestOffset); await Task.Delay(60);
                        Check($"{grid}: selection can change while a directory refresh is reading", !refreshing.IsCompleted);
                        await refreshing;
                        Check($"{grid}: completed refresh keeps the user's latest selection and scroll", panel.State.SelectedPaths.Contains(latestChoice) && Math.Abs(panel.State.ScrollOffset - latestOffset) < 1);
                    }
                    finally { PanelWindow.CheckReadDelayMilliseconds = readDelayBeforeRefresh; }
                    panel.SetCheckSelection(last, double.MaxValue); await Task.Delay(80);
                    if (grid)
                    {
                        string first = Directory.GetFiles(large).Order(StringComparer.OrdinalIgnoreCase).First();
                        panel.SetCheckSelection(first, 0); await Task.Delay(80);
                        Check("recycled grid returns to four columns at its beginning", panel.FirstRowColumns == 4 && panel.ItemBounds(first) != null);
                        panel.SetCheckSelection(last, double.MaxValue); await Task.Delay(80);
                        Check("recycled grid can revisit its last item", panel.ItemBounds(last) != null);
                        await panel.ReloadAsync(); await Task.Delay(80);
                        Check("1000 item grid refresh preserves last selection", panel.State.SelectedPaths.Contains(last) && panel.ItemBounds(last) != null);
                    }
                    if (!grid)
                    {
                        int initialCount = panel.EntryCount;
                        string streaming = Path.Combine(large, "持续写入自检.txt");
                        var writer = Task.Run(async () => { for (int update = 0; update < 30; update++) { File.WriteAllText(streaming, update.ToString()); await Task.Delay(75); } });
                        try
                        {
                            await Task.Delay(1700);
                            Check("continuous filesystem activity cannot postpone refresh indefinitely", panel.EntryCount == initialCount + 1);
                        }
                        finally { await writer; File.Delete(streaming); await panel.ReloadAsync(); }
                        TemporarilyHide();
                        string hiddenChange = Path.Combine(large, "隐藏期间新增自检.txt");
                        try
                        {
                            File.WriteAllText(hiddenChange, "恢复面板时再更新"); await Task.Delay(300);
                            Check("hidden panels defer unnecessary directory reads", panel.EntryCount == initialCount);
                            OpenRoot(Paths.DemoRoot, _rootAnchor, ExpandDirection.Right, false); await Task.Delay(400);
                            Check("restored panels apply changes from their hidden period", panel.EntryCount == initialCount + 1);
                        }
                        finally { File.Delete(hiddenChange); await panel.ReloadAsync(); }
                    }
                }
                Dismiss(); _preferences.Grid = false; OpenFromLauncher(); await _windows[0].Ready;
                var slowParent = _windows[0];
                int oldReadDelay = PanelWindow.CheckReadDelayMilliseconds;
                try
                {
                    PanelWindow.CheckReadDelayMilliseconds = 8;
                    OpenChild(slowParent, large, slowParent.ItemBounds(large)!.Value, ExpandDirection.Right, false);
                    var slowPanel = _windows[^1]; await slowPanel.ReadStarted;
                    Check("slow directory enumeration runs without blocking its parent", !slowPanel.Ready.IsCompleted && ReferenceEquals(_windows[0], slowParent));
                    PanelWindow.CheckReadDelayMilliseconds = 0;
                    string fastSibling = Path.Combine(Paths.DemoRoot, "01 项目资料");
                    OpenChild(slowParent, fastSibling, slowParent.ItemBounds(fastSibling)!.Value, ExpandDirection.Right, false);
                    await slowPanel.ReadFinished.WaitAsync(TimeSpan.FromSeconds(2)); await _windows[^1].Ready;
                    Check("switching branches cancels the retired directory read", slowPanel.ReadCancelled && _windows.Count == 2 && FileOperations.Same(_windows[^1].State.Path, fastSibling));
                    await Task.Delay(150);
                    Check("canceled directory read leaves no retired window", Application.Current.Windows.OfType<PanelWindow>().Count() == _windows.Count);
                }
                finally { PanelWindow.CheckReadDelayMilliseconds = oldReadDelay; }
            }
            finally { Dismiss(); if (FileOperations.IsInside(large, Paths.DemoRoot)) Directory.Delete(large, true); }
            Dismiss();
        }
        catch (Exception exception) { error = exception + "\n" + JsonSerializer.Serialize(_windows.Select(window => window.ScrollMetrics)); Paths.Log("Interaction checks: " + error); }
        finally
        {
            _preferences.DirectionGestures = oldGestures; _preferences.Grid = oldGrid; Palette.Theme = oldTheme;
            _checking = false;
            Dismiss(); Directory.CreateDirectory(Path.Combine(Paths.ProjectRoot, "artifacts"));
            File.WriteAllText(Path.Combine(Paths.ProjectRoot, "artifacts", "interaction-checks.json"), JsonSerializer.Serialize(new { build = CheckBuild.Identity, recordedAtUtc = DateTimeOffset.UtcNow, root = Paths.DemoRoot, data = Paths.Data, isolatedFixtures = Paths.CheckBase != null, checks, performance, error, note = "Real background WPF windows and file watchers with private temporary fixtures; controller-driven gestures, not physical mouse hold validation." }, new JsonSerializerOptions { WriteIndented = true }));
        }
        return error == null;
    }
    private void ExportPreview(string name)
    {
        if (_windows.Count == 0) return;
        double scale = Native.Scale;
        double minX = _windows.Min(window => window.Left), minY = _windows.Min(window => window.Top);
        double width = _windows.Max(window => window.Left + window.Width) - minX + 40;
        double height = _windows.Max(window => window.Top + window.Height) - minY + 70;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.DrawRectangle(Palette.Dark ? Brushes.DimGray : new SolidColorBrush(Color.FromRgb(237, 232, 223)), null, new Rect(0, 0, width, height));
            foreach (var window in _windows)
            {
                var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * scale), (int)Math.Ceiling(window.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                image.Render(window); drawing.DrawImage(image, new Rect(window.Left - minX + 20, window.Top - minY + 35, window.ActualWidth, window.ActualHeight));
            }
        }
        var output = new RenderTargetBitmap((int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); output.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(output));
        string directory = Path.Combine(Paths.ProjectRoot, "artifacts"); Directory.CreateDirectory(directory);
        using var file = File.Create(Path.Combine(directory, name)); encoder.Save(file);
    }
}
