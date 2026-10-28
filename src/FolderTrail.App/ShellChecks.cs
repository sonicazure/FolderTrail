using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace FolderTrail;

internal static class ShellChecks
{
    internal static int Run()
    {
        var checks = new List<object>();
        string fixture = Path.Combine(Paths.ProjectRoot, "test-data", "operation-checks", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        string target = Path.Combine(fixture, "target"); Directory.CreateDirectory(target);
        void Check(string name, bool condition) { checks.Add(new { name, passed = condition }); if (!condition) throw new InvalidOperationException(name); }
        try
        {
            string original = Path.Combine(fixture, "源文件.txt"); File.WriteAllText(original, "仅供径览进行本机文件操作测试。\r\n");
            var copied = ShellInterop.Perform([new(FileAction.Copy, original, target)], 0, true);
            Check("native copy reports actual result", copied.Count == 1 && copied[0].Actual == Path.Combine(target, "源文件.txt"));
            Check("copy preserves source and content", File.Exists(original) && File.ReadAllText(copied[0].Actual!) == File.ReadAllText(original));
            var renamed = ShellInterop.Perform([new(FileAction.Rename, copied[0].Actual!, Name: "已改名.txt")], 0, true);
            Check("native rename reports actual name", renamed.Count == 1 && File.Exists(Path.Combine(target, "已改名.txt")) && !File.Exists(copied[0].Actual));
            var moved = ShellInterop.Perform([new(FileAction.Move, renamed[0].Actual!, fixture, "已移动.txt")], 0, true);
            Check("native move reports actual result", moved.Count == 1 && File.Exists(Path.Combine(fixture, "已移动.txt")) && !File.Exists(renamed[0].Actual));
            var created = ShellInterop.Perform([new(FileAction.NewFolder, target, Name: "新文件夹")], 0, true);
            Check("native create folder reports actual result", created.Count == 1 && Directory.Exists(created[0].Actual));
            var recycled = ShellInterop.Perform([new(FileAction.Recycle, moved[0].Actual!)], 0, true);
            Check("delete goes to recycle bin with restore identity", recycled.Count == 1 && recycled[0].Recycled != null && !File.Exists(moved[0].Actual));
            var restored = ShellInterop.Perform([new(FileAction.Move, recycled[0].Recycled!, fixture, "已移动.txt")], 0, true);
            Check("recycled item can be restored by native shell", restored.Count == 1 && File.Exists(Path.Combine(fixture, "已移动.txt")));
            Check("restored contents match source", File.ReadAllText(Path.Combine(fixture, "已移动.txt")) == File.ReadAllText(original));
            using var operations = new FileOperations(path => FileOperations.IsInside(path, fixture));
            List<ShellChange> Run(ShellRequest request) => operations.ExecuteAsync([request], 0).GetAwaiter().GetResult();
            bool Undo(Func<string, bool>? confirm = null) => operations.UndoAsync(0, confirm ?? (_ => false)).GetAwaiter().GetResult();
            var copyJournal = Run(new(FileAction.Copy, original, target, "可撤销复制.txt"));
            Check("copy adds one undo transaction", operations.UndoCount == 1 && copyJournal.Count == 1);
            Check("copy undo recycles created copy only", Undo() && File.Exists(original) && !File.Exists(copyJournal[0].Actual));
            var renameJournal = Run(new(FileAction.Rename, original, Name: "改名撤销.txt"));
            Check("rename journal is reversible", Undo() && File.Exists(original) && !File.Exists(renameJournal[0].Actual));
            var moveJournal = Run(new(FileAction.Move, original, target));
            Check("move journal restores the original location", Undo() && File.Exists(original) && !File.Exists(moveJournal[0].Actual));
            Run(new(FileAction.Recycle, original));
            Check("recycle journal restores original contents", Undo() && File.Exists(original) && File.ReadAllText(original).Contains("本机", StringComparison.Ordinal));
            var newJournal = Run(new(FileAction.NewFolder, target, Name: "创建后撤销"));
            Check("new folder undo removes only created folder", Undo() && !Directory.Exists(newJournal[0].Actual));
            var changedJournal = Run(new(FileAction.Copy, original, target, "外部修改.txt"));
            File.WriteAllText(changedJournal[0].Actual!, "外部程序新增的内容");
            bool prompted = false;
            Check("modified target requires confirmation and cancellation preserves it", !Undo(_ => { prompted = true; return false; }) && prompted && File.Exists(changedJournal[0].Actual) && operations.UndoCount == 1);
            Check("confirmed undo keeps modified copy in recycle bin", Undo(_ => true) && !File.Exists(changedJournal[0].Actual));
            var selfCopy = Run(new(FileAction.Copy, original, fixture));
            Check("copy paste in same folder creates a distinct name", selfCopy.Count == 1 && !FileOperations.Same(selfCopy[0].Actual, original) && File.Exists(original));
            Undo();
            string tree = Path.Combine(fixture, "目录树"); Directory.CreateDirectory(Path.Combine(tree, "子目录")); File.WriteAllText(Path.Combine(tree, "子目录", "资料.txt"), "树内容");
            var treeCopy = Run(new(FileAction.Copy, tree, target));
            Check("directory copy preserves nested data", File.ReadAllText(Path.Combine(treeCopy[0].Actual!, "子目录", "资料.txt")) == "树内容");
            Check("directory copy undo preserves original nested data", Undo() && Directory.Exists(tree) && !Directory.Exists(treeCopy[0].Actual));
            bool rejected = false;
            try { Run(new(FileAction.Move, tree, Path.Combine(tree, "子目录"))); } catch (IOException) { rejected = true; }
            Check("move into own descendant is rejected", rejected && File.Exists(Path.Combine(tree, "子目录", "资料.txt")));
            var preferences = new Preferences(); var comparer = new FileEntryComparer(preferences);
            Check("natural ordering puts 2 before 10", comparer.Compare(new("a", "材料2.txt", false, null), new("b", "材料10.txt", false, null)) < 0);
            preferences.SortDescending = true;
            Check("folders remain first in descending order", comparer.Compare(new("a", "目录", true, null), new("b", "资料.txt", false, null)) < 0);
            Run(new(FileAction.Copy, original, target, "清空历史.txt"));
            operations.ClearAsync().GetAwaiter().GetResult();
            Check("closing a chain clears undo without changing completed files", operations.UndoCount == 0 && File.Exists(Path.Combine(target, "清空历史.txt")) && !Undo());
            Write(null); return 0;
        }
        catch (Exception error) { Write(error.ToString()); return 1; }
        void Write(string? error)
        {
            Directory.CreateDirectory(Path.Combine(Paths.ProjectRoot, "artifacts"));
            File.WriteAllText(Path.Combine(Paths.ProjectRoot, "artifacts", "shell-checks.json"), JsonSerializer.Serialize(new { fixture, checks, error }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
