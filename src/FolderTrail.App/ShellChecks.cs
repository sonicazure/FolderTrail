using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace FolderTrail;

internal static class ShellChecks
{
    internal static int Run()
    {
        var checks = new List<object>();
        var performance = new List<object>();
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
            var chainedCopy = Run(new(FileAction.Copy, original, target, "链式复制.txt"));
            Run(new(FileAction.Rename, chainedCopy[0].Actual!, Name: "链式改名.txt"));
            Check("first undo restores a renamed copy", Undo() && File.Exists(chainedCopy[0].Actual));
            Check("second undo recognizes its own restored copy", Undo() && !File.Exists(chainedCopy[0].Actual) && File.Exists(original));
            string newTreeName = "连续撤销目录";
            Run(new(FileAction.NewFolder, target, Name: newTreeName));
            string newTreePath = Path.Combine(target, newTreeName);
            var pastedIntoNew = Run(new(FileAction.Copy, original, newTreePath));
            Run(new(FileAction.Rename, pastedIntoNew[0].Actual!, Name: "嵌套改名.txt"));
            Check("nested rename and paste undo preserve the parent transaction", Undo() && Undo() && Directory.Exists(newTreePath) && Directory.GetFileSystemEntries(newTreePath).Length == 0);
            Check("empty new folder can be undone after nested operations", Undo() && !Directory.Exists(newTreePath));
            var externalChain = Run(new(FileAction.Copy, original, target, "外部修改链.txt"));
            File.AppendAllText(externalChain[0].Actual!, "不能被后续改名掩盖的外部修改");
            Run(new(FileAction.Rename, externalChain[0].Actual!, Name: "外部修改链已改名.txt"));
            Check("undo of later rename restores the externally modified file", Undo() && File.Exists(externalChain[0].Actual));
            bool chainPrompted = false;
            Check("earlier undo still warns about a modification predating the rename", !Undo(_ => { chainPrompted = true; return false; }) && chainPrompted && File.Exists(externalChain[0].Actual));
            Undo(_ => true);
            string caseName = "CaseSensitiveName.TXT"; string caseOriginal = Path.Combine(fixture, caseName);
            File.WriteAllText(caseOriginal, "大小写改名验证");
            Run(new(FileAction.Rename, caseOriginal, Name: "casesensitivename.txt"));
            Check("case only rename updates exact display spelling", Array.Exists(Directory.GetFiles(fixture), path => string.Equals(Path.GetFileName(path), "casesensitivename.txt", StringComparison.Ordinal)));
            Check("case only rename undo restores exact display spelling", Undo() && Array.Exists(Directory.GetFiles(fixture), path => string.Equals(Path.GetFileName(path), caseName, StringComparison.Ordinal)));
            Check("untagged external file clipboard defaults to copy", TransferFormats.PasteAction(null) == FileAction.Copy);
            Check("explicit native cut clipboard requests move", TransferFormats.PasteAction(new MemoryStream(BitConverter.GetBytes(2))) == FileAction.Move);
            Check("explicit copy clipboard preserves source", TransferFormats.PasteAction(BitConverter.GetBytes(1)) == FileAction.Copy);
            Check("truncated or ambiguous clipboard effect never implies cut", TransferFormats.PasteAction(new byte[] { 2 }) == FileAction.Copy && TransferFormats.PasteAction(BitConverter.GetBytes(3)) == FileAction.Copy);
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
            var subtle = Run(new(FileAction.Copy, original, target, "保留时间修改.txt"));
            string subtlePath = subtle[0].Actual!;
            var priorWriteTime = File.GetLastWriteTimeUtc(subtlePath);
            byte[] sameLength = File.ReadAllBytes(subtlePath); sameLength[0] ^= 1;
            File.WriteAllBytes(subtlePath, sameLength); File.SetLastWriteTimeUtc(subtlePath, priorWriteTime);
            prompted = false;
            Check("same length edit with restored modification time still prompts", !Undo(_ => { prompted = true; return false; }) && prompted && File.Exists(subtlePath));
            Check("declined subtle edit undo can later be confirmed", Undo(_ => true) && !File.Exists(subtlePath));
            string? stable = FileOperations.Signature(original);
            File.ReadAllBytes(original);
            Check("ordinary reads do not invalidate undo change signature", stable != null && stable == FileOperations.Signature(original));
            string stampTree = Path.Combine(fixture, "变更检测目录"); Directory.CreateDirectory(stampTree);
            string stampFile = Path.Combine(stampTree, "内层资料.txt"); File.WriteAllText(stampFile, "AAAA");
            string? treeBefore = FileOperations.Signature(stampTree); var childTime = File.GetLastWriteTimeUtc(stampFile);
            File.WriteAllText(stampFile, "BBBB"); File.SetLastWriteTimeUtc(stampFile, childTime);
            Check("nested same length edit changes directory signature", treeBefore != FileOperations.Signature(stampTree));
            bool rapidEditsDetected = true;
            for (int edit = 0; edit < 64; edit++)
            {
                string? prior = FileOperations.Signature(stampTree);
                File.WriteAllText(stampFile, edit.ToString("D4")); File.SetLastWriteTimeUtc(stampFile, childTime);
                if (prior == FileOperations.Signature(stampTree)) { rapidEditsDetected = false; break; }
            }
            Check("64 rapid same length edits with restored times are detected", rapidEditsDetected);
            using (var activeWriter = new FileStream(stampFile, FileMode.Open, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
            {
                Check("an active data writer disables the metadata shortcut", !FileChangeStamp.TryRead(stampFile, out _));
                bool liveEditsDetected = true;
                for (int edit = 0; edit < 16; edit++)
                {
                    string? prior = FileOperations.Signature(stampFile);
                    activeWriter.Position = 0; activeWriter.Write(BitConverter.GetBytes(edit)); activeWriter.Flush(true); File.SetLastWriteTimeUtc(stampFile, childTime);
                    if (prior == FileOperations.Signature(stampFile)) { liveEditsDetected = false; break; }
                }
                Check("edits from an already open writer are detected", liveEditsDetected);
            }
            string? fullBaseline = FileOperations.Signature(stampFile, true);
            Check("a content baseline stays valid when metadata reading becomes available", FileOperations.MatchesSignature(stampFile, fullBaseline));
            using (var mapping = MemoryMappedFile.CreateFromFile(stampFile, FileMode.Open, null, 4, MemoryMappedFileAccess.ReadWrite))
            using (var mappedWriter = mapping.CreateViewAccessor(0, 4, MemoryMappedFileAccess.ReadWrite))
            {
                string? beforeMappedEdit = FileOperations.Signature(stampFile);
                mappedWriter.Write(0, 789123); mappedWriter.Flush(); File.SetLastWriteTimeUtc(stampFile, childTime);
                Check("a flushed memory mapped edit is detected", beforeMappedEdit != FileOperations.Signature(stampFile));
            }
            string largeStamp = Path.Combine(fixture, "128MB 变更检测性能.tmp");
            try
            {
                using (var largeFile = File.Create(largeStamp)) largeFile.SetLength(128L * 1024 * 1024);
                var watch = Stopwatch.StartNew(); string? fast = FileOperations.Signature(largeStamp); double fastMs = watch.Elapsed.TotalMilliseconds;
                watch.Restart(); string? content = FileOperations.Signature(largeStamp, true); double contentMs = watch.Elapsed.TotalMilliseconds;
                performance.Add(new { bytes = 128L * 1024 * 1024, metadataBackend = fast?.StartsWith("metadata:", StringComparison.Ordinal) == true, signatureMilliseconds = fastMs, contentHashMilliseconds = contentMs });
                Check("large file signature and content fallback are both available", fast != null && content?.StartsWith("content:", StringComparison.Ordinal) == true);
                using (var changedFile = new FileStream(largeStamp, FileMode.Open, FileAccess.Write)) { changedFile.Position = changedFile.Length - 1; changedFile.WriteByte(1); }
                Check("large file last byte edit changes the signature", fast != FileOperations.Signature(largeStamp));
            }
            finally { if (File.Exists(largeStamp)) File.Delete(largeStamp); }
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
            string cleanupBase = Path.Combine(Paths.Data, "undo");
            string cleanupTree = Path.Combine(cleanupBase, "cleanup-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(cleanupTree, "只读目录"));
            string readOnlyCopy = Path.Combine(cleanupTree, "只读目录", "只读副本.txt");
            File.WriteAllText(readOnlyCopy, "仅清理生成的撤销副本"); File.SetAttributes(readOnlyCopy, FileAttributes.ReadOnly);
            File.SetAttributes(Path.GetDirectoryName(readOnlyCopy)!, FileAttributes.ReadOnly);
            FileOperations.DeleteJournalDirectory(cleanupTree, cleanupBase);
            Check("readonly undo copies are cleaned inside the private journal", !Directory.Exists(cleanupTree));
            bool cleanupRejected = false;
            try { FileOperations.DeleteJournalDirectory(fixture, cleanupBase); } catch (IOException) { cleanupRejected = true; }
            Check("journal cleanup rejects unrelated folders", cleanupRejected && File.Exists(original));
            string markedRoot = Path.Combine(fixture, "独立项目"); Directory.CreateDirectory(markedRoot); File.WriteAllText(Path.Combine(markedRoot, ".foldertrail-project"), "");
            string projectApp = Path.Combine(markedRoot, "app"); Directory.CreateDirectory(projectApp);
            Check("development app uses its explicitly marked parent", FileOperations.Same(Paths.ResolveProjectRoot(projectApp), markedRoot));
            string copiedApp = Path.Combine(markedRoot, "artifacts", "复制的便携版"); Directory.CreateDirectory(copiedApp);
            Check("portable copy never inherits an unrelated ancestor project", FileOperations.Same(Paths.ResolveProjectRoot(copiedApp), copiedApp));
            void Link(string path, string destination, string description = "")
            {
                object shellObject = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!)!;
                object? shortcutObject = null;
                try { dynamic shell = shellObject; dynamic shortcut = shell.CreateShortcut(path); shortcutObject = shortcut; shortcut.TargetPath = destination; shortcut.Description = description; shortcut.Save(); }
                finally { if (shortcutObject != null) Marshal.FinalReleaseComObject(shortcutObject); Marshal.FinalReleaseComObject(shellObject); }
            }
            var oldPolicy = AccessPolicy.Current;
            try
            {
                AccessPolicy.Current = new Preferences { TestOnly = true };
                string link = Path.Combine(fixture, "有效文件夹.lnk"); Link(link, target);
                Check("test mode ignores unrelated folder shortcut on hover", DesktopResolver.ResolveShortcut(link) == null);
                var drop = DesktopResolver.ResolveShortcut(link, true);
                Check("drop resolves folder before checking its allowed scope", drop != null && FileOperations.Same(drop.Path, target) && !AccessPolicy.Allows(drop.Path));
                AccessPolicy.Current = new Preferences { TestOnly = false };
                Check("desktop mode resolves a valid folder shortcut", FileOperations.Same(DesktopResolver.ResolveShortcut(link)?.Path, target));
                string broken = Path.Combine(fixture, "失效文件夹.lnk"); Link(broken, Path.Combine(fixture, "不存在的目录"));
                Check("broken folder shortcut supplies a concise error", DesktopResolver.ResolveShortcut(broken)?.Error != null);
                string fileLink = Path.Combine(fixture, "普通文件.lnk"); Link(fileLink, original);
                Check("ordinary file shortcut is not expanded as folder", DesktopResolver.ResolveShortcut(fileLink) == null);
                Check("network paths are rejected before filesystem probing", !AccessPolicy.IsPlainLocalPath(@"\\foldertrail-unavailable.invalid\share"));
                Check("relative clipboard paths cannot select an implicit working folder", !AccessPolicy.IsPlainLocalPath("relative.txt") && !Demo.IsAllowed("test-data\\资料.txt"));
                Check("a new local child path remains valid before creation", AccessPolicy.IsPlainLocalPath(Path.Combine(fixture, "尚未创建", "子目录")));
                string occupied = Path.Combine(fixture, Demo.ShortcutName + ".lnk"); Link(occupied, target, "原有入口，保持不动");
                string managed = Demo.CreateShortcut(fixture);
                Check("test shortcut preserves an unrelated existing name", !FileOperations.Same(managed, occupied) && FileOperations.Same(DesktopResolver.ResolveShortcut(occupied)?.Path, target));
                Check("new test shortcut points at portable project test tree", FileOperations.Same(DesktopResolver.ResolveShortcut(managed)?.Path, Paths.DemoRoot));
                Link(managed, Path.Combine(fixture, "旧项目位置"), "FolderTrail 专用测试目录");
                string repaired = Demo.CreateShortcut(fixture);
                Check("owned shortcut repairs a stale target without adding duplicates", FileOperations.Same(repaired, managed) && FileOperations.Same(DesktopResolver.ResolveShortcut(repaired)?.Path, Paths.DemoRoot));
            }
            finally { AccessPolicy.Current = oldPolicy; }
            Write(null); return 0;
        }
        catch (Exception error) { Write(error.ToString()); return 1; }
        void Write(string? error)
        {
            Directory.CreateDirectory(Path.Combine(Paths.ProjectRoot, "artifacts"));
            File.WriteAllText(Path.Combine(Paths.ProjectRoot, "artifacts", "shell-checks.json"), JsonSerializer.Serialize(new { fixture, checks, performance, error }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
