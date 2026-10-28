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
            var hint = new DirectionHint(false); hint.Update(new FolderTrail.Core.ScreenPoint(100, 100), FolderTrail.Core.ExpandDirection.Right); hint.Show();
            try
            {
                check("direction arrow has no visible text or card and cannot intercept input", hint.Content is System.Windows.Controls.Canvas canvas && canvas.Children.Count == 1 && canvas.Children[0] is System.Windows.Shapes.Path && !hint.IsHitTestVisible && Native.IsPassiveOverlay(new System.Windows.Interop.WindowInteropHelper(hint).Handle));
                var frame = new FolderTrail.Core.ScreenRect(400, 400, 400, 400);
                foreach(var direction in Enum.GetValues<FolderTrail.Core.ExpandDirection>())
                {
                    hint.Update(frame, direction);
                    double x = hint.Left * Native.Scale, y = hint.Top * Native.Scale;
                    bool outside = direction switch { FolderTrail.Core.ExpandDirection.Left => x + hint.Width * Native.Scale <= frame.X, FolderTrail.Core.ExpandDirection.Up => y + hint.Height * Native.Scale <= frame.Y, FolderTrail.Core.ExpandDirection.Down => y >= frame.Bottom, _ => x >= frame.Right };
                    check("arrow anchors to the panel exterior: " + direction, outside);
                }
                hint.UpdateLayout(); await Task.Delay(40);
                double scale = Native.Scale;
                var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(hint.Width * scale), (int)(hint.Height * scale), 96 * scale, 96 * scale, System.Windows.Media.PixelFormats.Pbgra32);
                bitmap.Render(hint.ArrowVisual); var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                using var output = File.Create(Path.Combine(Paths.ProjectRoot, "artifacts", "direction-arrow.png")); encoder.Save(output);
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
