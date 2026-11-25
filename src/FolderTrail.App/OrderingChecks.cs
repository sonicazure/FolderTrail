using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FolderTrail;

internal sealed partial class BrowserController
{
    private async Task RunOrderingChecksAsync(Action<string, bool> check)
    {
        var saved = _preferences.Copy();
        string fixture = Path.Combine(Paths.DemoRoot, "手动排列自检-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        string sub = Path.Combine(fixture, "文件夹"); Directory.CreateDirectory(sub);
        foreach (string name in new[] { "A.txt", "B.txt", "C.txt", "D.txt" }) File.WriteAllText(Path.Combine(fixture, name), name);
        try
        {
            var hint = new DirectionHint(false, "OrbitalArc", "Aqua");
            var frame = new FolderTrail.Core.ScreenRect(400, 400, 120, 120);
            hint.UpdateVector(frame, frame.Center, new FolderTrail.Core.ScreenPoint(frame.Center.X + 44, frame.Center.Y), FolderTrail.Core.ExpandDirection.Right, snap: true);
            hint.Show();
            try
            {
                check("1.4 fluid gesture hint has no visible card or text and cannot intercept input", hint.Content is GestureVisualCanvas && !hint.IsHitTestVisible && Native.IsPassiveOverlay(new System.Windows.Interop.WindowInteropHelper(hint).Handle));
                foreach (var direction in new FolderTrail.Core.ExpandDirection?[] { null, FolderTrail.Core.ExpandDirection.Left, FolderTrail.Core.ExpandDirection.Right, FolderTrail.Core.ExpandDirection.Up, FolderTrail.Core.ExpandDirection.Down })
                {
                    hint.UpdateCentered(frame, direction);
                    var bounds = hint.ScreenBounds;
                    bool centered = Math.Abs(bounds.Center.X - frame.Center.X) <= 2 && Math.Abs(bounds.Center.Y - frame.Center.Y) <= 2;
                    check("gesture hint centers directly over target folder: " + (direction?.ToString() ?? "Ready"), centered);
                }
                var work = Native.WorkArea(frame.Center);
                double scale = Native.ScaleForPoint(frame.Center);
                var visual = (GestureVisualCanvas)hint.ArrowVisual;
                foreach (var edgeIcon in new[] {
                    new FolderTrail.Core.ScreenRect(work.Center.X - 24 * scale, work.Y + 4 * scale, 48 * scale, 48 * scale),
                    new FolderTrail.Core.ScreenRect(work.X + 4 * scale, work.Y + 4 * scale, 48 * scale, 48 * scale)
                })
                {
                    hint.UpdateVector(edgeIcon, edgeIcon.Center, new(edgeIcon.Center.X + 42 * scale, edgeIcon.Center.Y), FolderTrail.Core.ExpandDirection.Right, snap: true);
                    hint.UpdateLayout();
                    var renderedCenter = visual.PointToScreen(visual.DrawingCenter);
                    check("screen-edge clamping moves the hint window while keeping its drawing over the desktop icon",
                        work.Contains(hint.ScreenBounds)
                        && Math.Abs(hint.ScreenBounds.Center.Y - edgeIcon.Center.Y) > 50 * scale
                        && Math.Abs(renderedCenter.X - edgeIcon.Center.X) <= 2
                        && Math.Abs(renderedCenter.Y - edgeIcon.Center.Y) <= 2);
                }
                // Export all 4 1.4.3 gesture skins (in default Aqua tone, full pull) for visual verification
                foreach (var (styleKey, _) in GestureSkins.Styles)
                {
                    hint.SetSkin(styleKey, "Aqua");
                    hint.UpdateVector(frame, frame.Center, new FolderTrail.Core.ScreenPoint(frame.Center.X + 120, frame.Center.Y), FolderTrail.Core.ExpandDirection.Right, snap: true);
                    await hint.ExportPreviewAsync($"gesture-{styleKey.ToLowerInvariant()}.png");
                }
                hint.SetSkin("OrbitalArc", "Aqua");
                await hint.ExportPreviewAsync("direction-arrow.png");
            }
            finally { hint.Close(); }
            check("manual group insertion removes selected rows before finding a surviving anchor", ManualOrder.Insert(["A", "B", "C", "D"], ["B", "C"], ["A", "B", "C", "D"], 4).SequenceEqual(["A", "D", "B", "C"]));
            check("dropping a selected group onto itself preserves its order", ManualOrder.Insert(["A", "B", "C", "D"], ["B", "C"], ["A", "B", "C", "D"], 2).SequenceEqual(["A", "B", "C", "D"]));
            var sizeSorted = new Preferences { SortBy = "Size" };
            ManualOrder.Place(sizeSorted, new(fixture, ["文件夹", "D.txt", "B.txt", "A.txt", "C.txt"], 2), ["C.txt"]);
            check("switching from metadata sorting to manual insertion preserves untouched visible order", sizeSorted.ManualOrders[ManualOrder.Key(fixture)].SequenceEqual(["文件夹", "D.txt", "C.txt", "B.txt", "A.txt"]));
            foreach (bool grid in new[] { false, true })
            {
                Dismiss(); _preferences.Grid = grid; _preferences.ManualFoldersFirst = true;
                OpenRoot(fixture, _rootAnchor, FolderTrail.Core.ExpandDirection.Right, false); var panel = _windows[0]; await panel.Ready;
                string[] before = panel.EntryNames;
                string[] moving = [Path.Combine(fixture, "C.txt"), Path.Combine(fixture, "D.txt")];
                check($"{grid}: native same-folder move is accepted as metadata reorder only", TransferFormats.CanDrop(moving, fixture, false, true));
                await OperateAsync(moving.Select(path => new ShellRequest(FileAction.Move, path, fixture)).ToArray(), panel, new(fixture, before, 1));
                check($"{grid}: multi-item manual insertion preserves folder-first and selected group order", panel.EntryNames.SequenceEqual(["文件夹", "C.txt", "D.txt", "A.txt", "B.txt"]) && moving.All(File.Exists));
                var loaded = Preferences.Load();
                check($"{grid}: reopening preferences preserves the manual directory order", loaded.ManualOrders[ManualOrder.Key(fixture)].SequenceEqual(panel.EntryNames));
                await panel.ReloadAsync();
                check($"{grid}: filesystem refresh keeps manual placement", panel.EntryNames[1] == "C.txt");
                check($"{grid}: insertion feedback uses a visible noninteractive adorner", panel.CheckInsertion(moving[0], false));
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Render);
                await Task.Delay(120);
                ExportPreview(grid ? "manual-insertion-grid.png" : "manual-insertion-list.png");
                await OperateAsync([new(FileAction.Rename, moving[0], Name: "C-renamed.txt")], panel);
                check($"{grid}: native rename keeps the manual position", panel.EntryNames[1] == "C-renamed.txt");
                await UndoAsync(panel);
                check($"{grid}: one undo restores filename and its saved manual position", panel.EntryNames[1] == "C.txt" && File.Exists(moving[0]));
                string external = Path.Combine(fixture, "C-external.txt");
                File.Move(moving[0], external); await Task.Delay(500); await panel.ReloadAsync();
                check($"{grid}: an external rename preserves manual position through the live watcher", panel.EntryNames[1] == "C-external.txt");
                File.Move(external, moving[0]); await Task.Delay(500); await panel.ReloadAsync();
                await UndoAsync(panel);
                check($"{grid}: pure reorder undo restores automatic order without touching file content", panel.EntryNames.SequenceEqual(before) && moving.All(path => File.ReadAllText(path) == Path.GetFileName(path)));
                string outside = Path.Combine(sub, "incoming.txt"); File.WriteAllText(outside, "cross layer insertion");
                await OperateAsync([new(FileAction.Move, outside, fixture)], panel, new(fixture, before, 2));
                check($"{grid}: cross-level move inserts at the requested row", panel.EntryNames[2] == "incoming.txt" && !File.Exists(outside));
                await UndoAsync(panel);
                check($"{grid}: one undo restores cross-level file and previous automatic order", File.ReadAllText(outside) == "cross layer insertion" && panel.EntryNames.SequenceEqual(before));
                File.Delete(outside);
                _preferences.ManualFoldersFirst = false;
                await OperateAsync([new(FileAction.Move, moving[0], fixture)], panel, new(fixture, before, 0));
                check($"{grid}: mixed manual mode can place a file before folders", panel.EntryNames[0] == "C.txt");
                await UndoAsync(panel); _preferences.ManualFoldersFirst = true;
                Dismiss();
            }
        }
        finally { Dismiss(); ApplySavedPreferences(saved); saved.Save(); Directory.Delete(fixture, true); }
    }
}
