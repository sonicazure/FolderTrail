using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FolderTrail.Core;

namespace FolderTrail;

internal sealed partial class BrowserController
{
    internal async Task<bool> RunInteractionChecksAsync(bool browsingOnly, string reportName)
    {
        var checks = new List<object>();
        var performance = new List<object>();
        bool oldGestures = _preferences.DirectionGestures, oldGrid = _preferences.Grid;
        string oldTheme = Palette.Theme, oldTone = Palette.Tone; string? error = null;
        _preferences.DirectionGestures = true;
        _checking = true;
        void Check(string name, bool condition) { checks.Add(new { name, passed = condition }); if (!condition) throw new InvalidOperationException(name); }
        try
        {
            if (reportName == "speed-checks.json")
            {
                await RunSpeedChecksAsync(Check, performance.Add);
                return true;
            }
            await RunStandbyChecksAsync(Check, performance.Add);
            await RunDesktopGestureChecksAsync(Check);
            await RunBrowsingPipelineChecksAsync(Check);
            if (browsingOnly) return true;
            if (Application.Current.MainWindow is LauncherWindow launcher)
            {
                string beforeConsoleTheme = Palette.Theme, beforeConsoleTone = Palette.Tone;
                double beforeWidth = launcher.Width, beforeHeight = launcher.Height;
                Palette.Theme = "Light";
                Palette.Tone = "Aqua";
                launcher.SelectTab(0); await launcher.ExportPreviewAsync("console-aqua-light.png");
                launcher.SelectTab(1); await launcher.ExportPreviewAsync("console-interaction.png");
                launcher.SelectTab(2); await launcher.ExportPreviewAsync("console-shortcuts.png");
                Palette.Tone = "Amber";
                launcher.SelectTab(0); await launcher.ExportPreviewAsync("console-amber-light.png");
                Palette.Tone = "Mist";
                launcher.SelectTab(0); await launcher.ExportPreviewAsync("console-mist-light.png");
                Palette.Theme = "Dark";
                Palette.Tone = "Aqua";
                launcher.SelectTab(0); await launcher.ExportPreviewAsync("console-aqua-dark.png");
                Palette.Tone = "Amber";
                launcher.SelectTab(0); await launcher.ExportPreviewAsync("console-amber-dark.png");
                Palette.Tone = "Mist";
                launcher.SelectTab(0); await launcher.ExportPreviewAsync("console-mist-dark.png");
                launcher.SelectTab(2); await launcher.ExportPreviewAsync("console-dark-settings.png", double.MaxValue);
                launcher.SelectTab(0);
                launcher.Width = launcher.MinWidth; launcher.Height = launcher.MinHeight;
                await launcher.ExportPreviewAsync("console-compact.png");
                Check("console footer actions stay visible in the minimum window", launcher.FooterFits);
                Check("console settings remain scrollable in the minimum window", launcher.SettingsScrolls);
                launcher.Width = beforeWidth; launcher.Height = beforeHeight;
                await launcher.ExportPreviewAsync("console-restored.png");
                // Render compact light & dark non-activating WPF tray menu for visual verification
                Palette.Theme = "Light"; Palette.Tone = "Aqua";
                var lightTray = new TrayMenuWindow(false, new(400, 400), () => { }, () => { }, () => { }, () => { }, backgroundCheck: true, forceDark: false);
                lightTray.Show(); Native.SendToBack(new System.Windows.Interop.WindowInteropHelper(lightTray).Handle);
                Check("1.3 tray menu is compact and never activates over taskbar overflow flyout", !lightTray.ShowActivated && lightTray.Width < 190);
                await lightTray.ExportPreviewAsync("tray-menu-light.png"); lightTray.Close();
                Palette.Theme = "Dark";
                var darkTray = new TrayMenuWindow(true, new(400, 400), () => { }, () => { }, () => { }, () => { }, backgroundCheck: true, forceDark: true);
                darkTray.Show(); Native.SendToBack(new System.Windows.Interop.WindowInteropHelper(darkTray).Handle);
                await darkTray.ExportPreviewAsync("tray-menu-dark.png"); darkTray.Close();
                Palette.Theme = beforeConsoleTheme; Palette.Tone = beforeConsoleTone;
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
                Check($"{grid}: active parent branch displays matching direction cue", _windows.Take(3).Select((window, index) => window.BranchDirectionGlyph(_windows[index + 1].State.Path) == DirectionGlyph(_windows[index + 1].ActualDirection)).All(value => value));
                Check($"{grid}: entries have no hover tooltips that obscure neighbors", !_windows[0].ItemHasTooltip(_windows[1].State.Path));
                var activeParent = _windows[0];
                string activeChildPath = _windows[1].State.Path;
                var expectedSelectedColor = ((SolidColorBrush)Palette.SelectionFill).Color;
                activeParent.SetCheckSelection(activeChildPath, 0);
                await Task.Delay(30);
                Check($"{grid}: selecting an expanded branch shows blue selection fill without hiding branch indicator", activeParent.BranchHighlighted(activeChildPath) && activeParent.BranchDirectionGlyph(activeChildPath).Length > 0 && activeParent.ItemBackgroundColor(activeChildPath) == expectedSelectedColor);
                Check($"{grid}: windows remain within work area", _windows.All(window => Native.WorkArea(window.SourceRow.Center).Contains(window.ScreenBounds)));
                Check($"{grid}: every immediate source row remains clear", _windows.Skip(1).All(window => !window.ScreenBounds.Intersects(window.SourceRow)));
                var themeWindows = _windows.ToArray();
                foreach (string tone in new[] { "Amber", "Aqua", "Mist" })
                {
                    Palette.Tone = tone;
                    Palette.Theme = "Dark"; await Task.Delay(35);
                    var darkSurface = Palette.Resolve(tone, true);
                    Check($"{grid}: switching to {tone} Dark updates existing panels and scrollbars",
                        _windows.All(window => window.CardColor == darkSurface.Background && window.ScrollbarColor == darkSurface.ScrollThumb));
                    Palette.Theme = "Light"; await Task.Delay(35);
                    var lightSurface = Palette.Resolve(tone, false);
                    Check($"{grid}: switching to {tone} Light keeps window identities and updates colors",
                        _windows.SequenceEqual(themeWindows) && _windows.All(window => window.CardColor == lightSurface.Background && window.ScrollbarColor == lightSurface.ScrollThumb));
                    if (!grid) ExportPreview($"cascade-{tone.ToLowerInvariant()}.png");
                }
                Palette.Tone = "Aqua"; Palette.Theme = "Light"; await Task.Delay(30);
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
                BeginRightGesture(parent, new FileEntry(path, Path.GetFileName(path), true, null), row, point, point);
                UpdateHold(new(point.X + 22 * Native.Scale, point.Y)); await Task.Delay(30);
                Check($"{grid}: right-drag slide automatically arms and targets right without interrupting live panels", GestureArmed && _hold?.Direction == ExpandDirection.Right);
                UpdateHold(new(point.X - 22 * Native.Scale, point.Y));
                Check($"{grid}: crossing source icon reverses live right-gesture target left", _hold?.Direction == ExpandDirection.Left);
                UpdateHold(new(point.X, point.Y - 22 * Native.Scale));
                Check($"{grid}: right-drag above icon targets upward", _hold?.Direction == ExpandDirection.Up);
                UpdateHold(new(point.X, point.Y + 22 * Native.Scale));
                Check($"{grid}: right-drag below icon targets downward", _hold?.Direction == ExpandDirection.Down);
                Check($"{grid}: escape cancels right-gesture", Escape());
                await Task.Delay(60);
                Check($"{grid}: canceled right-gesture preserves prior chain and state zero-flicker", _windows.Count == before.Count && _windows[^1].State.ScrollOffset == offset && _windows[^1].State.SelectedPaths.Contains(selected));
                // Verify committing a panel right-gesture on release applies the chosen direction immediately
                BeginRightGesture(parent, new FileEntry(path, Path.GetFileName(path), true, null), row, point, point);
                UpdateHold(new(point.X, point.Y + 22 * Native.Scale));
                Check($"{grid}: releasing right-gesture commits downward manual direction", FinishHold(new(point.X, point.Y + 22 * Native.Scale)) && _session.Levels[3].Direction == ExpandDirection.Down && _session.Levels[3].ManualDirection);
                RedirectPanel(_windows[3], before[3].State.Direction);
                // Header drag magnetic redirect and Alt+Arrow redirect
                var redirectTarget = _windows[3];
                var originalDir = _session.Levels[3].Direction;
                RedirectPanel(redirectTarget, ExpandDirection.Up);
                Check($"{grid}: Alt+Arrow redirect updates panel direction and parent cue", _session.Levels[3].Direction == ExpandDirection.Up && _windows[2].BranchDirectionGlyph(path) == DirectionGlyph(redirectTarget.ActualDirection));
                var dragStart = new ScreenPoint(redirectTarget.CardBounds.Center.X, redirectTarget.CardBounds.Y + 18 * Native.Scale);
                BeginHeaderDrag(redirectTarget, dragStart);
                UpdateHeaderDrag(new(dragStart.X + 36 * Native.Scale, dragStart.Y));
                Check($"{grid}: header drag magnetically snaps panel right", HeaderDragging && _session.Levels[3].Direction == ExpandDirection.Right);
                Check($"{grid}: escape cancels header drag and restores prior direction", Escape() && !HeaderDragging && _session.Levels[3].Direction == ExpandDirection.Up);
                RedirectPanel(redirectTarget, originalDir);
                string undoFixtureName = "99 手势撤销记录 " + Guid.NewGuid().ToString("N");
                string undoFixture = Path.Combine(Paths.DemoRoot, undoFixtureName);
                // Exercise the native undo stack without coupling gesture checks to the
                // system recycle bin. ShellChecks covers NewFolder undo and restoration.
                string undoOriginal = undoFixture + "-original";
                Directory.CreateDirectory(undoOriginal);
                try
                {
                    await _files.ExecuteAsync([new(FileAction.Rename, undoOriginal, Name: undoFixtureName)], 0);
                    Check($"{grid}: gesture fixture has an undo record", _files.UndoCount == 1 && Directory.Exists(undoFixture));
                    // Collapsing only the deepest level keeps ancestors and undo history intact
                    CollapseFrom(_windows[3], true);
                    Check($"{grid}: single-level collapse removes only the closed level and keeps undo history", _windows.Count == 3 && !_windows[2].BranchHighlighted(path) && _files.UndoCount == 1);
                    // Re-open 4th level via spring-loaded drag expansion check
                    BeginDrag();
                    try
                    {
                        OpenChildForDrag(_windows[2], path, _windows[2].ItemBounds(path)!.Value, path);
                        Check($"{grid}: spring-loaded folder drag opens child without ending drag", Dragging && _windows.Count == 4 && FileOperations.Same(_windows[3].State.Path, path));
                    }
                    finally { EndDrag(); }
                    await _windows[3].Ready;
                    // Restore original selection & scroll on deepest panel for later assertions
                    _windows[3].SetCheckSelection(selected, offset);
                    await Task.Delay(50);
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
                    var prefetch1 = FolderPrefetch.Start(nextRoot, _preferences);
                    _hold = new() { Path = nextRoot, Anchor = nextAnchor, Down = nextAnchor.Center, Last = nextAnchor.Center, Prefetch = prefetch1, Since = Environment.TickCount64 };
                    ArmHold(_hold);
                    UpdateHold(new(nextAnchor.Center.X + 22 * Native.Scale, nextAnchor.Center.Y));
                    Check($"{grid}: Option A desktop drag previews direction without disturbing live chain or old undo", GestureArmed && _hold?.Direction == ExpandDirection.Right && FileOperations.Same(_session.Root, rootPath) && _files.UndoCount == 1);
                    Check($"{grid}: desktop gesture escape is consumed", Escape());
                    Check($"{grid}: canceled desktop gesture preserves root anchor and chain immediately", FileOperations.Same(_session.Root, rootPath) && _rootAnchor == oldAnchor && _windows.Count == 4 && _hoverSuppression == nextAnchor);
                    Check($"{grid}: canceled desktop gesture preserves rename undo", await _files.UndoAsync(0, _ => false)
                        && !Directory.Exists(undoFixture) && Directory.Exists(undoOriginal));
                    await _files.ExecuteAsync([new(FileAction.Rename, undoOriginal, Name: undoFixtureName)], 0);
                    TemporarilyHide();
                    _hold = new() { Path = nextRoot, Anchor = nextAnchor, Down = nextAnchor.Center, Last = nextAnchor.Center, Since = Environment.TickCount64 };
                    ArmHold(_hold); UpdateHold(new(nextAnchor.Center.X + 22 * Native.Scale, nextAnchor.Center.Y));
                    Escape();
                    Check($"{grid}: canceled desktop gesture preserves hidden state", _session.Visibility == SessionVisibility.TemporarilyHidden && _windows.All(window => !window.IsVisible) && _files.UndoCount == 1);
                    OpenRoot(rootPath!, oldAnchor, ExpandDirection.Right, false);
                    var prefetch2 = FolderPrefetch.Start(nextRoot, _preferences);
                    await prefetch2.Task;
                    _hold = new() { Path = nextRoot, Anchor = nextAnchor, Down = nextAnchor.Center, Last = nextAnchor.Center, Prefetch = prefetch2, Since = Environment.TickCount64 };
                    ArmHold(_hold); UpdateHold(new(nextAnchor.Center.X + 22 * Native.Scale, nextAnchor.Center.Y));
                    FinishHold(new(nextAnchor.Center.X + 22 * Native.Scale, nextAnchor.Center.Y));
                    await _windows[0].Ready;
                    await _files.DrainAsync();
                    Check($"{grid}: committed desktop root opens on release using prefetched entries and closes old history", FileOperations.Same(_session.Root, nextRoot) && _windows[0].EntryCount > 0 && _files.UndoCount == 0);
                    // Restore the original four-level scene for the sibling and preview checks.
                    _rootAnchor = oldAnchor; _session.Restore(before.Select(view => view.State).ToList()); CloseWindowsFrom(0);
                    foreach (var view in before) { var restored = CreateWindow(_windows.Count); restored.SourceRow = view.SourceRow; _windows.Add(restored); restored.Place(view.Bounds, view.ActualDirection); restored.Reveal(); }
                    foreach (var window in _windows.ToArray()) await window.Ready;
                    RefreshBranchHighlights();
                }
                finally
                {
                    foreach (string own in new[] { undoFixture, undoOriginal })
                        if (Directory.Exists(own) && FileOperations.IsInside(own, Paths.DemoRoot)) Directory.Delete(own);
                }
                // Inline F2 rename checks (invalid name keeps editor open, Escape does not dismiss group, valid rename commits & undoes)
                var renamePanel = _windows[^1];
                string renameFixture = Path.Combine(renamePanel.State.Path, "99 行内改名自检-" + Guid.NewGuid().ToString("N")[..6] + ".txt");
                string renamedName = "99 行内改名完成-" + Guid.NewGuid().ToString("N")[..6] + ".txt";
                string renamedPath = Path.Combine(renamePanel.State.Path, renamedName);
                try
                {
                    File.WriteAllText(renameFixture, "inline rename check");
                    await renamePanel.ReloadAsync();
                    Check($"{grid}: inline rename opens on target entry without modal dialog", renamePanel.StartInlineRename(renameFixture) && renamePanel.IsInlineRenaming && Editing);
                    Check($"{grid}: global Escape yields to inline rename without dismissing group", !Escape() && _windows.Count == 4 && renamePanel.IsInlineRenaming);
                    renamePanel.SetInlineRenameText("非法:名称.txt");
                    Check($"{grid}: invalid inline rename name is rejected and keeps editor open", !await renamePanel.CommitInlineRenameAsync() && renamePanel.IsInlineRenaming && renamePanel.InlineRenameError.Length > 0);
                    renamePanel.SetInlineRenameText(renamedName);
                    Check($"{grid}: valid inline rename commits file change", await renamePanel.CommitInlineRenameAsync() && !renamePanel.IsInlineRenaming && !Editing && File.Exists(renamedPath) && !File.Exists(renameFixture));
                    await UndoAsync(renamePanel);
                    Check($"{grid}: undo restores inline renamed file", File.Exists(renameFixture) && !File.Exists(renamedPath));
                    Check($"{grid}: inline rename can be canceled cleanly", renamePanel.StartInlineRename(renameFixture));
                    renamePanel.CancelInlineRename();
                    Check($"{grid}: canceled inline rename leaves file untouched", !renamePanel.IsInlineRenaming && !Editing && File.Exists(renameFixture));
                }
                finally
                {
                    if (File.Exists(renamedPath)) File.Delete(renamedPath);
                    if (File.Exists(renameFixture)) File.Delete(renameFixture);
                    await renamePanel.ReloadAsync();
                }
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
                await watched.ReadFinished;
                await watched.ReloadAsync();
                await watched.ReadFinished;
                Check($"{grid}: closing menu resumes filesystem refresh", watched.EntryCount == priorCount + 1);
                File.Delete(menuFixture); await watched.ReloadAsync();
                _windows[0].SetCheckSelection(_windows[1].State.Path, 0);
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
                UpdateHold(new(desktopDown.X + 4 * Native.Scale, desktopDown.Y));
                Check($"{grid}: slight right-click jitter on desktop stays unarmed so context menu still works", _hold != null && !GestureArmed);
                FinishHold(desktopDown);
                Check($"{grid}: releasing an unarmed right-click leaves context menu unconsumed", !ShouldSuppressContextMenu);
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
            string shortcutFixture = Path.Combine(Paths.DemoRoot, "99 快捷方式与图标自检 " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(shortcutFixture);
            string shortcutTarget = Path.Combine(Paths.DemoRoot, "01 项目资料", "01 研究计划");
            string validLink = Path.Combine(shortcutFixture, "研究计划入口.lnk");
            string brokenLink = Path.Combine(shortcutFixture, "失效目录入口.lnk");
            string fileTarget = Path.Combine(shortcutFixture, "普通文档.txt");
            string fileLink = Path.Combine(shortcutFixture, "普通文档入口.lnk");
            string customIconDir = Path.Combine(shortcutFixture, "自定义图标目录");
            Directory.CreateDirectory(customIconDir);
            string customIni = Path.Combine(customIconDir, "desktop.ini");
            try
            {
                File.WriteAllText(fileTarget, "普通文档内容");
                ShellLinks.Create(validLink, shortcutTarget, "指向测试子目录");
                ShellLinks.Create(brokenLink, Path.Combine(shortcutFixture, "不存在的子目录"), "失效测试快捷方式");
                ShellLinks.Create(fileLink, fileTarget, "普通文件快捷方式");
                File.WriteAllText(customIni, "[.ShellClassInfo]\r\nIconResource=%SystemRoot%\\System32\\SHELL32.dll,43\r\n");
                File.SetAttributes(customIni, FileAttributes.Hidden | FileAttributes.System);
                File.SetAttributes(customIconDir, FileAttributes.Directory | FileAttributes.ReadOnly);
                Dismiss(); _preferences.Grid = false;
                OpenRoot(shortcutFixture, _rootAnchor, ExpandDirection.Right, false);
                var shortcutPanel = _windows[0]; await shortcutPanel.Ready;
                await shortcutPanel.ExactIconsFinished.WaitAsync(TimeSpan.FromSeconds(5));
                var validEntry = shortcutPanel.EntryFor(validLink);
                var brokenEntry = shortcutPanel.EntryFor(brokenLink);
                var fileLinkEntry = shortcutPanel.EntryFor(fileLink);
                var customDirEntry = shortcutPanel.EntryFor(customIconDir);
                Check("panel recognizes local folder shortcut as navigable with badge", validEntry is { IsFolderShortcut: true, IsNavigableDirectory: true, BadgeGlyph: "↗" } && FileOperations.Same(validEntry.NavigablePath, shortcutTarget));
                Check("panel reports broken folder shortcut without making it navigable", brokenEntry is { IsNavigableDirectory: false } && brokenEntry.ShortcutError != null);
                Check("panel leaves ordinary file shortcut as file item", fileLinkEntry is { IsNavigableDirectory: false, ShortcutError: null });
                Check("exact async icon loader fills frozen icons for shortcuts and custom folders", validEntry?.Icon is { IsFrozen: true } && customDirEntry?.Icon is { IsFrozen: true });
                shortcutPanel.EnsureEntryVisible(validLink);
                var linkBounds = shortcutPanel.ItemBounds(validLink);
                Check("folder shortcut exposes visible item bounds", linkBounds != null);
                OpenChild(shortcutPanel, validEntry!.NavigablePath, linkBounds!.Value, ExpandDirection.Right, false, validEntry.FullPath);
                var targetPanel = _windows[^1]; await targetPanel.Ready;
                Check("expanding a folder shortcut opens its target folder", _windows.Count == 2 && FileOperations.Same(targetPanel.State.Path, shortcutTarget) && targetPanel.EntryCount > 0);
                Check("expanding a folder shortcut tracks and highlights the shortcut entry", FileOperations.Same(targetPanel.State.SourceEntryPath, validLink) && shortcutPanel.BranchHighlighted(validLink));
                Check("physical bounds match per-monitor window bounds", Native.TryGetWindowBoundsPhysical(new System.Windows.Interop.WindowInteropHelper(targetPanel).Handle, out var actualBounds) && Math.Abs(actualBounds.X - targetPanel.ScreenBounds.X) <= 1 && Math.Abs(actualBounds.Width - targetPanel.ScreenBounds.Width) <= 1 && Native.ScaleForPoint(actualBounds.Center) >= 1);
                Dismiss();
            }
            finally
            {
                Dismiss();
                try
                {
                    if (Directory.Exists(customIconDir)) File.SetAttributes(customIconDir, FileAttributes.Directory);
                    if (File.Exists(customIni)) File.SetAttributes(customIni, FileAttributes.Normal);
                    if (Directory.Exists(shortcutFixture) && FileOperations.IsInside(shortcutFixture, Paths.DemoRoot)) Directory.Delete(shortcutFixture, true);
                }
                catch (Exception cleanup) { Paths.Log("Shortcut check cleanup: " + cleanup.Message); }
            }
            // 1.0 features: type-to-filter with Pinyin initials, Space Quick Look preview, Pin mode, hover hit resolution, multi-select hover suppression, global recall
            Dismiss(); _preferences.Grid = false;
            await DemonstrateAsync(); await Task.Delay(200);
            Check("1.0 fixture opens four levels", _windows.Count == 4);
            var rootPanel = _windows[0];
            var leafPanel = _windows[3];
            Check("hover target resolves deepest panel under pointer", ReferenceEquals(PanelAtPointOrFocused(leafPanel.ScreenBounds.Center), leafPanel));
            rootPanel.AppendFilterText("xm");
            Check("type-to-filter narrows visible entries using Chinese Pinyin initials", rootPanel.HasFilter && rootPanel.FilteredCount == 1 && rootPanel.EntryNames[0].Contains("项目资料", StringComparison.Ordinal));
            rootPanel.BackspaceFilter();
            Check("backspace trims one filter character while keeping filter bar active", rootPanel.HasFilter && rootPanel.FilterQuery == "x");
            Check("Escape clears active filter before dismissing panels", Escape() && !rootPanel.HasFilter && _windows.Count == 4 && rootPanel.FilteredCount == rootPanel.EntryCount);
            var multiFiles = Directory.GetFiles(leafPanel.State.Path).Where(p => (File.GetAttributes(p) & FileAttributes.Hidden) == 0).Order(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            var leafDirEntry = new FileEntry(Path.Combine(rootPanel.State.Path, "02 阅读与笔记"), "02 阅读与笔记", true, null);
            var listBox = typeof(PanelWindow).GetField("_list", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)?.GetValue(rootPanel) as System.Windows.Controls.ListBox;
            if (listBox != null)
            {
                var visibleTwo = listBox.Items.OfType<FileEntry>().Where(e => !e.IsDirectory).Take(2).ToArray();
                listBox.SelectedItems.Clear();
                foreach (var item in visibleTwo) listBox.SelectedItems.Add(item);
                Candidate(rootPanel, leafDirEntry, rootPanel.CardBounds);
                Check("multi-select (>=2 items) suppresses hover folder expansion", rootPanel.SelectedCount == 2 && _candidate == null);
                listBox.SelectedItems.Clear();
            }
            string previewTextFile = multiFiles[0];
            Check("Space Quick Look opens text preview without closing panels", TogglePreviewFor(leafPanel, leafPanel.EntryFor(previewTextFile)) && IsPreviewOpen);
            await PreviewWindow!.LoadFinished.WaitAsync(TimeSpan.FromSeconds(5));
            Check("text preview renders as Text kind", PreviewWindow.PreviewKind == "Text");
            string previewPng = Path.Combine(leafPanel.State.Path, "99 速览图自检-" + Guid.NewGuid().ToString("N")[..6] + ".png");
            try
            {
                var wb = new WriteableBitmap(32, 32, 96, 96, PixelFormats.Bgra32, null);
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(wb));
                using (var fs = File.Create(previewPng)) enc.Save(fs);
                await leafPanel.ReloadAsync();
                Check("Space Quick Look switches to PNG image preview", TogglePreviewFor(leafPanel, leafPanel.EntryFor(previewPng)) && IsPreviewOpen);
                await PreviewWindow!.LoadFinished.WaitAsync(TimeSpan.FromSeconds(5));
                Check("image preview renders as Image kind", PreviewWindow.PreviewKind == "Image");
                Check("Space Quick Look previews folders cleanly", TogglePreviewFor(rootPanel, rootPanel.EntryFor(Path.Combine(rootPanel.State.Path, "02 阅读与笔记"))) && IsPreviewOpen);
                await PreviewWindow!.LoadFinished.WaitAsync(TimeSpan.FromSeconds(5));
                Check("folder preview renders as Folder kind", PreviewWindow.PreviewKind == "Folder");
                Check("Escape closes Quick Look preview without dismissing panels", Escape() && !IsPreviewOpen && _windows.Count == 4);
            }
            finally { if (File.Exists(previewPng)) File.Delete(previewPng); await leafPanel.ReloadAsync(); }
            TogglePin();
            HideForExternalActivity();
            Check("Pin mode 1 (Desktop) keeps panels visible without claiming Topmost", PinMode == PinMode.Desktop && Pinned && !WantsTopmost && _session.Visibility == SessionVisibility.Visible && _windows.All(w => w.IsVisible));
            Check("1.1 header buttons use Hand cursor and pin button uses attached property without local background override", _windows.All(w => w.HeaderButtonsUseHandCursor && !w.PinButtonHasLocalBackground && w.PinVisualPinned && !w.PinVisualTopmost));
            TogglePin();
            Check("Pin mode 2 (Topmost) elevates WantsTopmost and shows topmost indicator", PinMode == PinMode.Topmost && Pinned && WantsTopmost && _windows.All(w => w.PinVisualPinned && w.PinVisualTopmost && !w.PinButtonHasLocalBackground));
            TogglePin();
            Check("Pin mode 3rd click returns to unpinned normal state", PinMode == PinMode.None && !Pinned && !WantsTopmost && _windows.All(w => !w.PinVisualPinned && !w.PinVisualTopmost && !w.PinButtonHasLocalBackground));

            // 1.1 short-folder height check (4 entries must display fully with zero scroll) & OpenXML document preview check
            string shortDir = Path.Combine(Paths.DemoRoot, "99 四项短目录自检 " + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(shortDir);
            try
            {
                Directory.CreateDirectory(Path.Combine(shortDir, "01 子目录甲"));
                Directory.CreateDirectory(Path.Combine(shortDir, "02 子目录乙"));
                File.WriteAllText(Path.Combine(shortDir, "03 备忘录.txt"), "短目录测试文本");
                string docxPath = Path.Combine(shortDir, "04 方案摘要.docx");
                using (var archive = ZipFile.Open(docxPath, ZipArchiveMode.Create))
                {
                    var docEntry = archive.CreateEntry("word/document.xml");
                    using var writer = new StreamWriter(docEntry.Open(), Encoding.UTF8);
                    writer.Write("<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:r><w:t>径览 1.1 文档速览校验内容</w:t></w:r></w:p></w:body></w:document>");
                }
                foreach (bool shortGrid in new[] { false, true })
                {
                    Dismiss();
                    _preferences.Grid = shortGrid;
                    OpenRoot(shortDir, _rootAnchor, ExpandDirection.Right, false);
                    var sp = _windows[0];
                    await sp.Ready;
                    await Task.Delay(80);
                    Check($"1.1 {shortGrid}: 4-entry short folder shows all items with zero scrollbar truncation", sp.EntryCount == 4 && sp.ScrollableHeight <= 0.5);
                    if (!shortGrid)
                    {
                        Check("1.1 OpenXML docx opens in Quick Look", TogglePreviewFor(sp, sp.EntryFor(docxPath)) && IsPreviewOpen);
                        await PreviewWindow!.LoadFinished.WaitAsync(TimeSpan.FromSeconds(5));
                        Check("1.1 docx renders via OpenXmlDocument fallback in background checks", PreviewWindow.PreviewKind == "OpenXmlDocument");
                        ClosePreview();
                    }
                }
                // Verify native PDF handler registry discovery executes cleanly without throwing.
                _ = PreviewHandlers.ResolveHandlerClsid(".pdf");
            }
            finally
            {
                Dismiss();
                _preferences.Grid = false;
                if (Directory.Exists(shortDir) && FileOperations.IsInside(shortDir, Paths.DemoRoot)) Directory.Delete(shortDir, true);
            }
            await DemonstrateAsync(); await Task.Delay(150);

            // 1.2 / 1.2.1 stability & coexistence checks: 3-state pin, screen-coord EntryAtCursor, root Space fallback, universal Backspace, Win+D self-heal, stale menu pruning
            Check("1.2 normal desktop browsing panels do not claim Topmost over other widgets", !WantsTopmost && _windows.All(w => !w.Topmost));
            Check("1.2 Native.IsOwnWindow recognizes all FolderTrail panel windows", _windows.All(w => Native.IsOwnWindow(new System.Windows.Interop.WindowInteropHelper(w).Handle)));
            // Verify physical screen-coordinate EntryAtCursor works even when panel is inactive/backgrounded
            var checkTargetPath = _windows[1].State.Path;
            var checkTargetRect = _windows[0].ItemBounds(checkTargetPath);
            var hitByScreen = checkTargetRect != null ? _windows[0].EntryAtCursor(checkTargetRect.Value.Center) : null;
            Check("1.2.1 EntryAtCursor resolves entry from physical screen coordinates even while window is inactive", hitByScreen != null && FileOperations.Same(hitByScreen.FullPath, checkTargetPath));
            // Verify Space preview fallback when cursor rests on desktop root anchor before entering panel
            _windows[0].SetCheckSelection("", 0);
            Check("1.2.1 Space preview works when pointer still rests on desktop root icon", TogglePreviewFor(_windows[0], null, _rootAnchor.Center) && IsPreviewOpen);
            await PreviewWindow!.LoadFinished.WaitAsync(TimeSpan.FromSeconds(5));
            Check("1.2.1 desktop root fallback renders Folder preview", PreviewWindow.PreviewKind == "Folder");
            ClosePreview();
            // Verify 3-state pin cycle + direct right-click unpin
            CyclePinMode();
            Check("1.2.1 first pin click pins on desktop without Topmost", PinMode == PinMode.Desktop && Pinned && !WantsTopmost);
            CyclePinMode();
            Check("1.2.1 second pin click promotes to global Topmost", PinMode == PinMode.Topmost && Pinned && WantsTopmost);
            SetPinMode(PinMode.None);
            Check("1.2.1 right-click quick unpin clears PinMode immediately", PinMode == PinMode.None && !Pinned && !WantsTopmost && _windows.All(w => !w.Topmost));
            Check("1.2 universal Backspace collapses deepest level (4 -> 3) regardless of hover", HandleBackspaceAction() && _windows.Count == 3);
            Check("1.2 second Backspace collapses next deepest level (3 -> 2)", HandleBackspaceAction() && _windows.Count == 2);
            var orphanMenu = new System.Windows.Controls.ContextMenu();
            MenuOpened(orphanMenu);
            Check("1.2 open menu marks interaction paused", InteractionPaused);
            PruneStaleMenus();
            Check("1.2 stale closed menu automatically self-heals instead of deadlocking Tick", !InteractionPaused);
            // Simulate Win+D hiding a visible panel while session stayed Visible, then returning and hovering the same root folder
            _windows[0].Hide();
            OpenRoot(Paths.DemoRoot, _rootAnchor, ExpandDirection.Right, false);
            await Task.Delay(80);
            Check("1.2 hovering the same root folder after external hide (Win+D) self-heals and reveals panels", _windows.Count >= 1 && _windows.All(w => w.IsVisible));

            await DemonstrateAsync(); await Task.Delay(150);

            // 1.3.0 checks: filter box Backspace strict boundary, multi-open independent pinned preview windows, auto-hide timeout, repeated external dismiss self-heal
            var filterPanel = _windows[0];
            filterPanel.AppendFilterText("xm");
            Check("1.3 filter opens genuine TextBox bar", filterPanel.IsFilterOpen && filterPanel.FilterQuery == "xm");
            filterPanel.BackspaceFilter();
            filterPanel.BackspaceFilter();
            Check("1.3 deleting all filter chars keeps filter box open with empty query", filterPanel.IsFilterOpen && filterPanel.FilterQuery == "");
            Check("1.3 extra Backspace while empty filter box is open NEVER collapses folder levels", HandleBackspaceAction() && HandleBackspaceAction() && _windows.Count == 4 && filterPanel.IsFilterOpen);
            Check("1.3 Escape exits empty filter box without closing panels", Escape() && !filterPanel.IsFilterOpen && _windows.Count == 4);
            Check("1.3 after exiting filter box Backspace resumes collapsing deepest level", HandleBackspaceAction() && _windows.Count == 3);

            // Multi-open independent pinned preview windows (limit enforcement, Desktop <-> Topmost toggle without 3rd-click close, survive panel Dismiss)
            int savedPreviewLimit = _preferences.MaxPinnedPreviews;
            int savedAutoHide = _preferences.AutoHideMilliseconds;
            try
            {
                await DemonstrateAsync(); await Task.Delay(120);
                var previewSource = _windows[^1];
                var sampleFiles = Directory.GetFiles(previewSource.State.Path).Order(StringComparer.OrdinalIgnoreCase).Take(3).ToArray();
                Check("1.3 fixture provides at least 3 files for multi-window preview test", sampleFiles.Length == 3);
                _preferences.MaxPinnedPreviews = 2;
                Check("1.3 open ephemeral preview #1", TogglePreviewFor(previewSource, previewSource.EntryFor(sampleFiles[0])) && IsPreviewOpen);
                var win1 = PreviewWindow!;
                await win1.LoadFinished.WaitAsync(TimeSpan.FromSeconds(5));
                Check("1.3 1st pin click detaches preview #1 into independent Desktop window", win1.CyclePin() && PinnedPreviewCount == 1 && PreviewWindow == null && win1.PinMode == PinMode.Desktop && win1.PinVisualPinned && !win1.PinVisualTopmost);
                await win1.ExportPreviewAsync("pinned-preview.png");
                Check("1.3 2nd pin click switches independent preview #1 to Topmost", win1.CyclePin() && win1.PinMode == PinMode.Topmost && win1.PinVisualTopmost);
                Check("1.3 3rd pin click toggles back to Desktop WITHOUT closing the window", win1.CyclePin() && win1.PinMode == PinMode.Desktop && win1.IsVisible && PinnedPreviewCount == 1);
                Check("1.3 Space on file #2 opens new ephemeral preview without replacing pinned #1", TogglePreviewFor(previewSource, previewSource.EntryFor(sampleFiles[1])) && IsPreviewOpen && !ReferenceEquals(PreviewWindow, win1));
                var win2 = PreviewWindow!;
                await win2.LoadFinished.WaitAsync(TimeSpan.FromSeconds(5));
                Check("1.3 pinning preview #2 succeeds up to configured limit (2)", win2.CyclePin() && PinnedPreviewCount == 2 && PreviewWindow == null);
                Check("1.3 Space on file #3 opens ephemeral preview while 2 pinned windows stay open", TogglePreviewFor(previewSource, previewSource.EntryFor(sampleFiles[2])) && IsPreviewOpen);
                var win3 = PreviewWindow!;
                await win3.LoadFinished.WaitAsync(TimeSpan.FromSeconds(5));
                Check("1.3 pinning preview #3 is refused when limit (2) is reached", !win3.CyclePin() && PinnedPreviewCount == 2 && !win3.IsPinned);
                Dismiss(suppressHoverAtRoot: false);
                Check("1.3 dismissing folder panels closes ephemeral preview #3 while preserving all pinned independent windows", !IsPreviewOpen && !win3.IsVisible && PinnedPreviewCount == 2 && win1.IsVisible && win2.IsVisible);
                CloseSpecificPreview(win1);
                Check("1.3 closing via X removes only that independent preview window", PinnedPreviewCount == 1 && !win1.IsVisible && win2.IsVisible);
                CloseAllPinnedPreviews();
                Check("1.3 CloseAllPinnedPreviews cleans up remaining pinned windows", PinnedPreviewCount == 0 && !win2.IsVisible);

                // Pointer leave auto-hide checks
                _preferences.AutoHideMilliseconds = 1000;
                OpenFromLauncher(); await _windows[0].Ready;
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var outsidePoint = new ScreenPoint(-9999, -9999);
                var insidePoint = _windows[0].ScreenBounds.Center;
                Check("1.3 auto-hide records leave timestamp without closing prematurely", !EvaluateAutoHideAt(outsidePoint, 10000) && _windows.Count == 1);
                Check("1.3 auto-hide waits before threshold (600ms < 1000ms)", !EvaluateAutoHideAt(outsidePoint, 10600) && _windows.Count == 1);
                Check("1.3 returning inside panel resets auto-hide countdown", !EvaluateAutoHideAt(insidePoint, 10700) && _windows.Count == 1);
                Check("1.3 leaving again starts fresh countdown", !EvaluateAutoHideAt(outsidePoint, 11000) && _windows.Count == 1);
                Check("1.3 leaving past 1000ms auto-dismisses unpinned panels", EvaluateAutoHideAt(outsidePoint, 12000) && _windows.Count == 0 && _hoverSuppression == null);

                // Pinned panels never auto-hide
                OpenFromLauncher(); await _windows[0].Ready;
                SetPinMode(PinMode.Desktop);
                Check("1.3 pinned panels do not auto-hide when pointer leaves", !EvaluateAutoHideAt(outsidePoint, 20000) && !EvaluateAutoHideAt(outsidePoint, 25000) && _windows.Count == 1);
                SetPinMode(PinMode.None);

                // Open filter bar prevents auto-hide
                _windows[0].AppendFilterText("a");
                Check("1.3 open filter bar prevents auto-hide", !EvaluateAutoHideAt(outsidePoint, 30000) && !EvaluateAutoHideAt(outsidePoint, 35000) && _windows.Count == 1);
                _windows[0].ClearFilter();

                // AutoHideMilliseconds = 0 disables auto-hide
                _preferences.AutoHideMilliseconds = 0;
                Check("1.3 auto-hide disabled when set to 0ms", !EvaluateAutoHideAt(outsidePoint, 40000) && !EvaluateAutoHideAt(outsidePoint, 45000) && _windows.Count == 1);
                Dismiss(suppressHoverAtRoot: false);

                // Desktop defaults and default gesture appearance
                var freshDefaults = new Preferences();
                Check("Desktop enabled by default, auto-hide off, hold hint 200ms, OrbitalArc + Aqua",
                    !freshDefaults.TestOnly && !freshDefaults.GlobalRecallEnabled
                    && freshDefaults.AutoHideMilliseconds == 0 && freshDefaults.HoldMilliseconds == 200
                    && freshDefaults.GestureStyle == "OrbitalArc" && freshDefaults.GestureTone == "Aqua");
                string? checkBase = Paths.CheckBase;
                try
                {
                    Paths.CheckBase = Path.Combine(checkBase!, "preference-migration");
                    string settingsFile = Path.Combine(Paths.Data, "settings.json");
                    Paths.WriteAtomic(settingsFile, """{"desktopEnabled":false,"explorerEnabled":true,"testOnly":true,"globalRecallEnabled":true,"globalRecallHotkey":"Ctrl+Shift+Space","gestureTone":"Amber"}""");
                    var previous = Preferences.Load();
                    Check("Retired desktop and test switches no longer disable desktop browsing", !previous.TestOnly);
                    Check("Legacy settings retain the global recall toggle, hotkey and shared tone",
                        previous.GlobalRecallEnabled && previous.GlobalRecallHotkey == "Ctrl+Shift+Space" && previous.GestureTone == "Amber");
                    previous.Save();
                    using var saved = JsonDocument.Parse(File.ReadAllText(settingsFile));
                    Check("Saving preferences discards retired switches and leaves test mode internal",
                        !saved.RootElement.TryGetProperty("desktopEnabled", out _)
                        && !saved.RootElement.TryGetProperty("explorerEnabled", out _)
                        && !saved.RootElement.TryGetProperty("testOnly", out _));
                    Paths.WriteAtomic(settingsFile, """{"testOnly":true}""");
                    previous = Preferences.Load();
                    Check("Older test-only preferences also open in desktop mode", !previous.TestOnly);
                }
                finally { Paths.CheckBase = checkBase; }

                // 1.5.1 downward expansion from long-filename desktop folder uses exact IconBounds while keeping long filename in auto-hide safe zone
                double checkScale = Native.Scale;
                var tallDesktopItem = new ScreenRect(260 * checkScale, 80 * checkScale, 76 * checkScale, 180 * checkScale);
                var desktopIconAnchor = DesktopResolver.ComputeIconAnchor(tallDesktopItem, checkScale);
                OpenRoot(Paths.DemoRoot, desktopIconAnchor, ExpandDirection.Down, true, hitBounds: tallDesktopItem, fromDesktop: true);
                await _windows[0].Ready;
                var openedCard = _windows[0].CardBounds;
                Check("1.5.1 downward expansion starts tightly below real folder icon silhouette instead of below long multi-line filename",
                    _windows[0].ActualDirection == ExpandDirection.Down
                    && openedCard.Y >= desktopIconAnchor.Bottom - 2
                    && openedCard.Y < tallDesktopItem.Bottom - 40 * checkScale);
                var labelPoint = new ScreenPoint(tallDesktopItem.Center.X, tallDesktopItem.Bottom - 12 * checkScale);
                Check("1.5.1 auto-hide safe zone still covers full filename area even when panel anchors to icon silhouette",
                    IsCursorInAutoHideSafeZone(labelPoint));
                // 1.5.1 immediate synchronous Dismiss closes panel immediately (no 90ms fade collision with Win11 context menu)
                Dismiss(suppressHoverAtRoot: false, immediate: true);
                Check("1.5.1 immediate Dismiss closes panels synchronously with zero fading ghost windows",
                    _windows.Count == 0 && Application.Current.Windows.OfType<PanelWindow>().Count() == 0);

                // 1.5.1 resilient STA probe recycles a hung thread cleanly and completes subsequent requests fast
                var probeRunner = new ResilientStaRunner("FolderTrail CheckProbe");
                var (hungTimedOut, _) = await probeRunner.RunWithTimeoutAsync(() => { System.Threading.Thread.Sleep(240); return 1; }, timeoutMs: 60);
                var (freshTimedOut, freshVal) = await probeRunner.RunWithTimeoutAsync(() => 42, timeoutMs: 300);
                Check("1.5.1 ResilientStaRunner recycles timed-out STA probe thread and recovers immediately",
                    hungTimedOut && !freshTimedOut && freshVal == 42);

                // 1.5.1 watchdog heals orphaned inline-edit lock even while panels remain open, and hook reinstall succeeds cleanly
                OpenFromLauncher(); await _windows[0].Ready;
                _editing = true;
                HealOrphanedStates(Environment.TickCount64);
                Check("1.5.1 watchdog clears orphaned inline-edit lock even while panels are open", !_editing);
                // 1.5.5 regression: panel interactive bounds exclude transparent shadow margin so adjacent desktop icons never leak right-drags
                var shadowMarginPt = new ScreenPoint(_windows[0].ScreenBounds.X + 2, _windows[0].ScreenBounds.Center.Y);
                Check("1.5.5 transparent shadow border around PanelWindow is excluded from InsidePanels hit cache",
                    !InsidePanels(shadowMarginPt) && InsidePanels(_windows[0].CardBounds.Center));
                Dismiss(suppressHoverAtRoot: false, immediate: true);

                // 1.5.5 regression: HealOrphanedStates running right after WM_RBUTTONUP commits an armed directional hold instead of silently canceling it
                var healAnchor = desktopIconAnchor;
                _hold = new() { Path = Paths.DemoRoot, Anchor = healAnchor, VisualAnchor = healAnchor, Down = healAnchor.Center, Last = healAnchor.Center, Since = Environment.TickCount64 };
                ArmHold(_hold);
                UpdateHold(new(healAnchor.Center.X + 24 * checkScale, healAnchor.Center.Y));
                _hooks.ForceClearPhysicalButtons();
                HealOrphanedStates(Environment.TickCount64);
                Check("1.5.5 HealOrphanedStates commits armed directional hold on button release instead of showing arrow without folder",
                    _hold == null && _windows.Count == 1 && FileOperations.Same(_windows[0].State.Path, Paths.DemoRoot));
                await _windows[0].Ready;
                Dismiss(suppressHoverAtRoot: false, immediate: true);

                // 1.5.1 tighter 9-DIP lock threshold eliminates 6-12 DIP dead zone on desktop drags
                var tightCenter = desktopIconAnchor.Center;
                _hold = new() { Path = Paths.DemoRoot, Anchor = desktopIconAnchor, VisualAnchor = desktopIconAnchor, Down = tightCenter, Last = tightCenter, Since = Environment.TickCount64 };
                UpdateHold(new(tightCenter.X + 10.5 * checkScale, tightCenter.Y));
                Check("1.5.1 short 10.5-DIP flick drag arms and locks direction cleanly without dead zone", GestureArmed && _hold?.Direction == ExpandDirection.Right);
                CancelGesture();
                // 1.4.4 regression check: active 60fps CompositionTarget.Rendering animation MUST NEVER starve PanelWindow Ready/Opacity reveal!
                var stressHint = EnsureHint();
                stressHint.BeginGesture(false, "TidalBow", "Aqua", _rootAnchor, _rootAnchor.Center, new(_rootAnchor.Center.X + 42 * Native.Scale, _rootAnchor.Center.Y), ExpandDirection.Right, snap: false);
                Native.SendToBack(new System.Windows.Interop.WindowInteropHelper(stressHint).Handle);
                try
                {
                    OpenRoot(Paths.DemoRoot, _rootAnchor, ExpandDirection.Right, true);
                    await _windows[0].Ready.WaitAsync(TimeSpan.FromSeconds(2));
                    await Task.Delay(_preferences.AnimationMilliseconds + 120);
                    Check("1.4.4 PanelWindow completes Ready and fades to full opacity even while 60fps gesture animation runs continuously",
                        _windows.Count == 1 && _windows[0].IsVisible && _windows[0].Opacity >= 0.99);
                    Dismiss(suppressHoverAtRoot: false);
                }
                finally { stressHint.HideGesture(); }

                // 1.4.4 singleton pooled DirectionHint reuse across 10 consecutive gestures with zero window leaks
                var pooledRef = EnsureHint();
                for (int i = 0; i < 10; i++)
                {
                    pooledRef.BeginGesture(false, "OrbitalArc", "Aqua", _rootAnchor, _rootAnchor.Center, new(_rootAnchor.Center.X + 36 * Native.Scale, _rootAnchor.Center.Y), ExpandDirection.Right, snap: false);
                    pooledRef.HideGesture();
                }
                Check("1.4.4 pooled DirectionHint reuses a single window across repeated gestures without leaks",
                    ReferenceEquals(EnsureHint(), pooledRef) && Application.Current.Windows.OfType<DirectionHint>().Count() == 1 && !pooledRef.IsVisible);

                // 1.4.4 export full-pull renders for all 4 gesture skins
                foreach (var (skinKey, _) in GestureSkins.Styles)
                {
                    var previewHint = new DirectionHint(false, skinKey, "Aqua");
                    previewHint.UpdateVector(new ScreenRect(300, 300, 96, 96), new ScreenPoint(348, 348), new ScreenPoint(430, 348), ExpandDirection.Right, snap: true);
                    previewHint.Show();
                    Native.SendToBack(new System.Windows.Interop.WindowInteropHelper(previewHint).Handle);
                    await previewHint.ExportPreviewAsync($"gesture-{skinKey.ToLowerInvariant()}.png");
                    previewHint.DisposeWindow();
                }

                // 1.4.3 desktop icon anchor centers tightly onto the top 48-DIP folder glyph (~25.5 DIP from top), unaffected by selected multi-line filename height
                var shortIconItem = new ScreenRect(200, 100, 152, 152);
                var longSelectedItem = new ScreenRect(200, 100, 152, 360);
                var shortAnchor = DesktopResolver.ComputeIconAnchor(shortIconItem, 2.0);
                var longAnchor = DesktopResolver.ComputeIconAnchor(longSelectedItem, 2.0);
                Check("1.4.3 desktop icon anchor stays locked onto the top folder glyph center regardless of selected multi-line filename height",
                    shortAnchor == longAnchor && Math.Abs(longAnchor.Width - 96) < 0.5 && Math.Abs(longAnchor.Center.Y - (longSelectedItem.Y + 51)) < 2.0);

                // 1.4.2 desktop trigger modes & quick middle-click open verification
                Check("1.4.2 default desktop trigger is RightDrag", freshDefaults.DesktopTrigger == "RightDrag");
                string oldTrigger = _preferences.DesktopTrigger;
                try
                {
                    _preferences.DesktopTrigger = "Middle";
                    Check("1.4.2 Middle trigger disables right-button desktop interception and enables middle-button trigger", !DesktopRightTriggerEnabled && DesktopMiddleTriggerEnabled);
                    _preferences.DesktopTrigger = "Both";
                    Check("1.4.2 Both trigger enables both right and middle desktop gestures", DesktopRightTriggerEnabled && DesktopMiddleTriggerEnabled);
                    OpenDesktopQuickMiddle(new Hold { Path = Paths.DemoRoot, Anchor = _rootAnchor, Button = GestureButton.Middle, Down = _rootAnchor.Center, Last = _rootAnchor.Center, Since = Environment.TickCount64 });
                    await _windows[0].Ready;
                    Check("1.4.2 quick middle-click opens desktop folder first layer immediately", _windows.Count == 1 && _windows[0].IsVisible && FileOperations.Same(_windows[0].State.Path, Paths.DemoRoot));
                    Dismiss(suppressHoverAtRoot: false);
                }
                finally { _preferences.DesktopTrigger = oldTrigger; }

                // Repeated open -> external-click dismiss cycles must never leave suppression or stale locks
                for (int cycle = 0; cycle < 15; cycle++)
                {
                    OpenFromLauncher(); await _windows[0].Ready;
                    Dismiss(suppressHoverAtRoot: false);
                }
                await Task.Delay(220);
                Check("1.3 15 consecutive open/external-dismiss cycles leave zero suppression, zero locks, and zero ghost windows",
                    _hoverSuppression == null && !InteractionPaused && Application.Current.Windows.OfType<PanelWindow>().Count() == 0);
            }
            finally
            {
                _preferences.MaxPinnedPreviews = savedPreviewLimit;
                _preferences.AutoHideMilliseconds = savedAutoHide;
                CloseAllPinnedPreviews();
            }

            await DemonstrateAsync(); await Task.Delay(150);
            ToggleGlobalRecall();
            Check("global recall hides visible chain while keeping levels", _session.Visibility == SessionVisibility.TemporarilyHidden && _windows.Count == 4 && _windows.All(w => !w.IsVisible) && !WantsTopmost);
            ToggleGlobalRecall();
            Check("global recall restores full hidden chain in place and requests topmost", _session.Visibility == SessionVisibility.Visible && _windows.Count == 4 && _windows.All(w => w.IsVisible) && WantsTopmost);
            Dismiss();
            ToggleGlobalRecall();
            await _windows[0].Ready;
            Check("global recall from closed state opens last root directory", _windows.Count == 1 && _windows[0].IsVisible && FileOperations.Same(_windows[0].State.Path, Paths.DemoRoot) && WantsTopmost);
            Dismiss();
            Check("1.2 dismissing clears recalled topmost flag", !WantsTopmost);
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

            // Multi-language hot-switch verification across all 10 supported locales
            string savedLanguage = I18n.ConfiguredLanguage;
            try
            {
                Check("exactly 10 supported interface languages are registered", I18n.SupportedLanguages.Length == 10);
                if (Application.Current?.MainWindow is LauncherWindow settingsWindow)
                {
                    foreach (var lang in I18n.SupportedLanguages)
                    {
                        I18n.SetLanguage(lang.Code);
                        settingsWindow.UpdateLayout();
                        await Task.Delay(15);
                        string title = I18n.T("app.settingsTitle");
                        Check($"locale {lang.Code} loads and keeps launcher footer/scroll healthy",
                            !string.IsNullOrWhiteSpace(title)
                            && title != "app.settingsTitle"
                            && settingsWindow.FooterFits
                            && settingsWindow.SettingsScrolls);
                    }
                }
            }
            finally
            {
                I18n.SetLanguage(savedLanguage);
            }
        }
        catch (Exception exception) { error = exception + "\n" + JsonSerializer.Serialize(_windows.Select(window => window.ScrollMetrics)); Paths.Log("Interaction checks: " + error); }
        finally
        {
            _preferences.DirectionGestures = oldGestures; _preferences.Grid = oldGrid; Palette.Theme = oldTheme; Palette.Tone = oldTone;
            _checking = false;
            CloseAllPinnedPreviews();
            Dismiss(); Directory.CreateDirectory(Path.Combine(Paths.ProjectRoot, "artifacts"));
            File.WriteAllText(Path.Combine(Paths.ProjectRoot, "artifacts", reportName), JsonSerializer.Serialize(new { build = CheckBuild.Identity, recordedAtUtc = DateTimeOffset.UtcNow, root = Paths.DemoRoot, data = Paths.Data, isolatedFixtures = Paths.CheckBase != null, checks, performance, error, note = "Real background WPF windows and file watchers with private temporary fixtures; controller-driven gestures, not physical mouse hold validation." }, new JsonSerializerOptions { WriteIndented = true }));
        }
        return error == null;
    }
    private async Task RunDesktopGestureChecksAsync(Action<string, bool> check)
    {
        int originalDelay = PanelWindow.CheckReadDelayMilliseconds;
        int originalAutoHide = _preferences.AutoHideMilliseconds;
        try
        {
            check("desktop list and shell view route right presses by the window under the pointer",
                Native.IsDesktopListHit("SysListView32", "WorkerW") && Native.IsDesktopListHit("SHELLDLL_DefView", "Progman"));
            check("ordinary application list views and overlay windows keep their own right press",
                !Native.IsDesktopListHit("SysListView32", "CabinetWClass") && !Native.IsDesktopListHit("Button", "WorkerW"));
            check("a confirmed non-folder gives a held right button back to Windows",
                !CanArmDesktopHold(null, false, false, out var handBack) && handBack);
            check("an unresolved hit timeout cannot start a native drag",
                !CanArmDesktopHold(null, true, false, out handBack) && !handBack);
            var cursor = Native.Cursor();
            int before = _hooks.ReinstallCount;
            long endOfIdle = _hooks.LastMouseEventTick + 61000;
            _pendingDesktopPress = new PendingDesktopPress { Button = GestureButton.Right, Since = endOfIdle };
            CheckHookHealth(cursor, endOfIdle, () => true);
            check("idle mouse recovery never interrupts a pending desktop press", _hooks.ReinstallCount == before);
            _pendingDesktopPress = null;
            CheckHookHealth(cursor, endOfIdle, () => false);
            check("idle mouse recovery respects a blocked input desktop", _hooks.ReinstallCount == before);
            endOfIdle += 2500;
            CheckHookHealth(cursor, endOfIdle, () => true);
            check("mouse hook registration rebases the cursor and awaits a real callback",
                _hooks.ReinstallCount == before + 1
                && _hooks.LastHookPoint == cursor && _hooks.AwaitingMouseCallback);
            CheckHookHealth(cursor, endOfIdle + 2500, () => true);
            CheckHookHealth(cursor, endOfIdle + 61000, () => true);
            check("one idle interval cannot repeatedly reinstall a still-unconfirmed mouse hook", _hooks.ReinstallCount == before + 1);
            check("session recovery reinstalls both input hooks", _hooks.Reinstall(cursor, includeKeyboard: true));

            var anchor = new ScreenRect(300, 240, 48, 48);
            var press = new PendingDesktopPress { Button = GestureButton.Right, Generation = ++_desktopPressGeneration,
                Down = anchor.Center, Since = Environment.TickCount64, ReleasedAfterDrag = true,
                ReleasedPoint = new(anchor.Center.X + 32 * Native.Scale, anchor.Center.Y) };
            _pendingDesktopPress = press;
            HealOrphanedStates(press.Since + 700);
            check("a confirmed right drag survives a 700ms delay in delivering the hit result",
                ReferenceEquals(_pendingDesktopPress, press));
            _pendingDesktopPress = null;
            PanelWindow.CheckReadDelayMilliseconds = 150;
            _preferences.AutoHideMilliseconds = 700;
            OpenReleasedDesktopDrag(press, new DesktopHit(Paths.DemoRoot, anchor, anchor));
            var panel = _windows.Single();
            check("a desktop drag requests the topmost window band without pinning the trail",
                NeedsTopmostBand && !Pinned && !WantsTopmost);
            ReleaseDesktopLayer();
            check("leaving the desktop restores the normal window band", !NeedsTopmostBand);
            OpenRoot(Paths.DemoRoot, anchor, ExpandDirection.Right, manual: true, fromDesktop: true, gestureId: press.Generation);
            check("dragging the same folder again restores its desktop presentation",
                ReferenceEquals(_windows.Single(), panel) && NeedsTopmostBand);
            SetPinMode(PinMode.Topmost);
            ReleaseDesktopLayer();
            check("leaving the desktop preserves an explicit topmost pin", NeedsTopmostBand && WantsTopmost);
            SetPinMode(PinMode.None);
            check("unpinning after leaving the desktop restores the normal band", !NeedsTopmostBand);
            check("a delayed outside click from an older gesture cannot close the new root",
                OutsidePressStillApplies(panel, press.Generation) && !OutsidePressStillApplies(panel, press.Generation - 1));
            check("the released drag shows its root before enumeration completes",
                panel.IsVisible && panel.Opacity > 0 && !panel.Ready.IsCompleted && FileOperations.Same(panel.State.Path, Paths.DemoRoot));
            check("the title appears immediately without a loading message or an interactive blank list",
                !panel.IsShowingLoadingMessage && !panel.IsContentInteractive);
            var outside = new ScreenPoint(-9999, -9999);
            if (!panel.HasPresentedContent)
                check("auto-hide ignores time before the first rendered frame",
                    !EvaluateAutoHideAt(outside, 1000) && !EvaluateAutoHideAt(outside, 2000) && _leaveSince == 0);
            await Task.Delay(2050);
            check("the first frame appears while the folder read is still pending after two seconds",
                panel.HasPresentedContent && panel.Opacity >= .99 && !panel.Ready.IsCompleted);
            check("a genuinely slow directory displays the delayed loading message",
                panel.IsShowingLoadingMessage && !panel.IsContentInteractive);
            check("700ms auto-hide leaves the loading panel open while the pointer stays inside",
                !EvaluateAutoHideAt(panel.CardBounds.Center, 3100) && !EvaluateAutoHideAt(panel.CardBounds.Center, 4100));
            PanelWindow.CheckReadDelayMilliseconds = 0;
            await panel.Ready.WaitAsync(TimeSpan.FromSeconds(5));
            check("the original visible panel receives the folder contents", _windows.Count == 1
                && ReferenceEquals(_windows[0], panel) && panel.EntryCount > 0 && panel.IsContentInteractive && !panel.IsShowingLoadingMessage);
            check("700ms auto-hide still closes the rendered panel after the pointer leaves",
                !EvaluateAutoHideAt(outside, 4200) && EvaluateAutoHideAt(outside, 4900));
            var prefetched = FolderPrefetch.Start(Paths.DemoRoot, _preferences);
            await prefetched.Task.WaitAsync(TimeSpan.FromSeconds(5));
            OpenRoot(Paths.DemoRoot, anchor, ExpandDirection.Right, true, prefetched: prefetched);
            panel = _windows.Single();
            check("a prefetched directory opens with populated rows and the final height",
                panel.EntryCount > 0 && panel.IsContentInteractive && !panel.IsShowingLoadingMessage
                && Math.Abs(panel.ScreenBounds.Height - panel.LayoutSize.Height) <= 2);

            await panel.Ready;
            string childPath = Directory.EnumerateDirectories(Paths.DemoRoot).First();
            var childAnchor = panel.ItemBounds(childPath) ?? panel.HeaderBounds;
            bool animationEnabled = _preferences.Animations && SystemParameters.ClientAreaAnimation;
            PanelWindow.CheckReadDelayMilliseconds = 150;
            OpenChild(panel, childPath, childAnchor, ExpandDirection.Right, true);
            var child = _windows[1];
            check("a slow child starts the opening slide before its rows are read",
                child.IsVisible && !child.Ready.IsCompleted && child.IsOpeningSlideActive == animationEnabled);
            await Task.Delay(_preferences.AnimationMilliseconds + 100);
            check("the child slide finishes independently of a slow directory read",
                !child.IsOpeningSlideActive && !child.Ready.IsCompleted && !child.IsContentInteractive);
            PanelWindow.CheckReadDelayMilliseconds = 0;
            await child.Ready.WaitAsync(TimeSpan.FromSeconds(5));
            check("the slow child fills the same panel after its opening motion", child.IsContentInteractive);
            check("new rows use the direction slide after a cold read", child.IsContentSlideActive == animationEnabled);
            await Task.Delay(170);
            check("the content slide settles and keeps the rows interactive", !child.IsContentSlideActive && child.IsContentInteractive);
            CollapseDeepest(restoreParentFocus: false);

            var fastChild = FolderPrefetch.Start(childPath, _preferences);
            await fastChild.Task.WaitAsync(TimeSpan.FromSeconds(5));
            OpenChild(panel, childPath, childAnchor, ExpandDirection.Right, true, prefetched: fastChild);
            check("a prefetched child uses the same opening slide", _windows[1].IsContentInteractive
                && _windows[1].IsOpeningSlideActive == animationEnabled);

            var hint = EnsureHint();
            try
            {
                hint.BeginGesture(false, "OrbitalArc", "Aqua", anchor, anchor.Center,
                    new(anchor.Center.X + 42, anchor.Center.Y), ExpandDirection.Right, snap: true);
                var hintBounds = hint.ScreenBounds;
                await Task.Delay(130);
                for (int offset = 43; offset <= 62; offset++)
                    hint.QueueVector(anchor, anchor.Center, new(anchor.Center.X + offset, anchor.Center.Y), ExpandDirection.Right);
                await Task.Delay(70);
                var frame = (DrawingVisual)VisualTreeHelper.GetChild(hint.ArrowVisual, 0);
                check("the gesture draws moving frames without repositioning its overlay for the same anchor",
                    hint.ScreenBounds == hintBounds && !frame.ContentBounds.IsEmpty);
            }
            finally { hint.HideGesture(); }
        }
        finally
        {
            _pendingDesktopPress = null;
            PanelWindow.CheckReadDelayMilliseconds = originalDelay;
            _preferences.AutoHideMilliseconds = originalAutoHide;
            Dismiss(immediate: true);
        }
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
            drawing.DrawRectangle(Palette.Canvas, null, new Rect(0, 0, width, height));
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
