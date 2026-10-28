using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace FolderTrail;

internal static class ConflictChecks
{
    internal static int Run()
    {
        string fixture = Path.Combine(Paths.ProjectRoot, "test-data", "conflict-checks", Guid.NewGuid().ToString("N"));
        string target = Path.Combine(fixture, "target"); Directory.CreateDirectory(target);
        var checks = new List<object>(); string phase = "preparing";
        void Write(string? error = null) { Paths.WriteAtomic(Path.Combine(Paths.ProjectRoot, "artifacts", "conflict-checks.json"), JsonSerializer.Serialize(new { build = CheckBuild.Identity, recordedAtUtc = DateTimeOffset.UtcNow, fixture, phase, checks, error }, new JsonSerializerOptions { WriteIndented = true })); }
        void Check(string name, bool value) { checks.Add(new { name, passed = value }); if (!value) throw new InvalidOperationException(name); }
        using var operations = new FileOperations(path => FileOperations.IsInside(path, fixture));
        try
        {
            string source = Path.Combine(fixture, "移动替换自检.txt"), existing = Path.Combine(target, "移动替换自检.txt");
            File.WriteAllText(source, "SOURCE"); File.WriteAllText(existing, "TARGET");
            phase = "move-replace-choose-replace"; Write();
            operations.ExecuteAsync([new(FileAction.Move, source, target)], 0).GetAwaiter().GetResult();
            Check("move replacement completes", !File.Exists(source) && File.ReadAllText(existing) == "SOURCE");
            Check("undo replacement restores both originals", operations.UndoAsync(0, _ => false).GetAwaiter().GetResult() && File.ReadAllText(source) == "SOURCE" && File.ReadAllText(existing) == "TARGET");
            string folder = Path.Combine(fixture, "目录合并自检"), targetFolder = Path.Combine(target, "目录合并自检");
            Directory.CreateDirectory(folder); Directory.CreateDirectory(targetFolder);
            File.WriteAllText(Path.Combine(folder, "合并冲突.txt"), "SOURCE SHARED"); File.WriteAllText(Path.Combine(folder, "仅来源.txt"), "SOURCE ONLY");
            File.WriteAllText(Path.Combine(targetFolder, "合并冲突.txt"), "TARGET SHARED"); File.WriteAllText(Path.Combine(targetFolder, "仅目标.txt"), "TARGET ONLY");
            phase = "folder-merge-choose-replace"; Write();
            operations.ExecuteAsync([new(FileAction.Move, folder, target)], 0).GetAwaiter().GetResult();
            Check("directory merge preserves target-only and transfers source-only", File.Exists(Path.Combine(targetFolder, "仅来源.txt")) && File.Exists(Path.Combine(targetFolder, "仅目标.txt")));
            Check("directory merge creates undo transaction", operations.UndoCount == 1);
            operations.UndoAsync(0, _ => false).GetAwaiter().GetResult();
            Check("undo merge restores exact source tree", Directory.GetFiles(folder).Length == 2 && File.ReadAllText(Path.Combine(folder, "合并冲突.txt")) == "SOURCE SHARED");
            Check("undo merge restores exact target tree", Directory.GetFiles(targetFolder).Length == 2 && File.ReadAllText(Path.Combine(targetFolder, "合并冲突.txt")) == "TARGET SHARED" && !File.Exists(Path.Combine(targetFolder, "仅来源.txt")));
            string first = Path.Combine(fixture, "先完成自检.txt"), second = Path.Combine(fixture, "取消冲突自检.txt");
            File.WriteAllText(first, "FIRST"); File.WriteAllText(second, "SECOND"); File.WriteAllText(Path.Combine(target, Path.GetFileName(second)), "KEEP TARGET");
            phase = "partial-batch-choose-cancel"; Write();
            try { operations.ExecuteAsync([new(FileAction.Copy, first, target), new(FileAction.Copy, second, target)], 0).GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
            Check("cancel preserves already completed first copy", File.Exists(Path.Combine(target, Path.GetFileName(first))));
            Check("cancel preserves conflicting target", File.ReadAllText(Path.Combine(target, Path.GetFileName(second))) == "KEEP TARGET");
            Check("partial batch still has one undo transaction", operations.UndoCount == 1);
            operations.UndoAsync(0, _ => false).GetAwaiter().GetResult();
            Check("undo partial batch removes only completed copy", !File.Exists(Path.Combine(target, Path.GetFileName(first))) && File.Exists(first) && File.Exists(second));
            phase = "passed"; Write(); return 0;
        }
        catch (Exception error) { phase = "failed"; Write(error.ToString()); return 1; }
    }
}
