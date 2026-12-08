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
            bool metadataRestored = false;
            operations.RecordOrderUndoAsync(fixture, () => metadataRestored = true, false).GetAwaiter().GetResult();
            Check("metadata-only arrangement creates one undo transaction", operations.UndoCount == 1);
            Check("metadata-only undo does not alter source content", Undo() && metadataRestored && File.Exists(original));
            var coupledMove = Run(new(FileAction.Move, original, target, "带顺序移动.txt"));
            bool allowMetadataUndo = false; int metadataAttempts = 0;
            operations.RecordOrderUndoAsync(fixture, () => { metadataAttempts++; return File.Exists(original) && allowMetadataUndo; }, true).GetAwaiter().GetResult();
            Check("arrangement attaches to its native move transaction", operations.UndoCount == 1);
            Check("native files restore before metadata undo and a canceled callback stays retryable", !Undo() && File.Exists(original) && !File.Exists(coupledMove[0].Actual) && operations.UndoCount == 1);
            allowMetadataUndo = true;
            Check("retrying metadata undo does not repeat the already restored file move", Undo() && metadataAttempts == 2 && operations.UndoCount == 0 && File.Exists(original));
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
            string bulkSource = Path.Combine(fixture, "批量来源"), bulkTarget = Path.Combine(fixture, "批量目标");
            Directory.CreateDirectory(bulkSource); Run(new(FileAction.NewFolder, fixture, Name: "批量目标"));
            var bulkFiles = new List<string>();
            for (int item = 0; item < 12; item++) { string path = Path.Combine(bulkSource, $"批量资料 {item:00}.txt"); File.WriteAllText(path, "批量内容 " + item); bulkFiles.Add(path); }
            var bulkCopied = operations.ExecuteAsync(bulkFiles.ConvertAll(path => new ShellRequest(FileAction.Copy, path, bulkTarget)), 0).GetAwaiter().GetResult();
            Check("native batch copy reports every completed item", bulkCopied.Count == 12 && Directory.GetFiles(bulkSource).Length == 12 && Directory.GetFiles(bulkTarget).Length == 12);
            Check("native batch copy has one reversible transaction", operations.UndoCount == 2 && Undo() && Directory.GetFiles(bulkTarget).Length == 0);
            var bulkMoved = operations.ExecuteAsync(bulkFiles.ConvertAll(path => new ShellRequest(FileAction.Move, path, bulkTarget)), 0).GetAwaiter().GetResult();
            Check("native batch move and undo restore every original", bulkMoved.Count == 12 && Directory.GetFiles(bulkSource).Length == 0 && Undo() && Directory.GetFiles(bulkSource).Length == 12);
            var bulkRecycled = operations.ExecuteAsync(bulkFiles.ConvertAll(path => new ShellRequest(FileAction.Recycle, path)), 0).GetAwaiter().GetResult();
            Check("native batch recycle retains every restore identity", bulkRecycled.Count == 12 && bulkRecycled.TrueForAll(change => change.Recycled != null) && Directory.GetFiles(bulkSource).Length == 0);
            Check("native batch recycle undo restores all contents", Undo() && Directory.GetFiles(bulkSource).Length == 12 && File.ReadAllText(bulkFiles[11]) == "批量内容 11");
            var bulkFolders = new List<string>();
            foreach (string label in new[] { "目录甲", "目录乙" }) { string path = Path.Combine(bulkSource, label); Directory.CreateDirectory(Path.Combine(path, "内层")); File.WriteAllText(Path.Combine(path, "内层", "资料.txt"), label); bulkFolders.Add(path); }
            var foldersCopied = operations.ExecuteAsync(bulkFolders.ConvertAll(path => new ShellRequest(FileAction.Copy, path, bulkTarget)), 0).GetAwaiter().GetResult();
            Check("native batch folder copy retains top level journal identities", foldersCopied.Count == 2 && File.ReadAllText(Path.Combine(bulkTarget, "目录甲", "内层", "资料.txt")) == "目录甲");
            Check("native batch folder undo removes only copied trees", Undo() && Directory.GetFileSystemEntries(bulkTarget).Length == 0 && File.Exists(Path.Combine(bulkSource, "目录乙", "内层", "资料.txt")));
            Check("parent folder undo remains valid after several native batches", Undo() && !Directory.Exists(bulkTarget));
            Run(new(FileAction.NewFolder, fixture, Name: "批量外部变更"));
            string alteredParent = Path.Combine(fixture, "批量外部变更");
            operations.ExecuteAsync(bulkFiles.GetRange(0, 2).ConvertAll(path => new ShellRequest(FileAction.Copy, path, alteredParent)), 0).GetAwaiter().GetResult();
            string externalChild = Path.Combine(alteredParent, "其他程序新增.txt"); File.WriteAllText(externalChild, "必须保留并提示");
            Check("batch undo preserves an unrelated external child", Undo() && Directory.GetFiles(alteredParent).Length == 1 && File.Exists(externalChild));
            bool parentPrompted = false;
            Check("parent undo cannot hide unrelated external changes behind its own batch", !Undo(_ => { parentPrompted = true; return false; }) && parentPrompted && File.Exists(externalChild));
            Undo(_ => true);
            string? crossBase = Environment.GetEnvironmentVariable("FOLDERTRAIL_CROSS_VOLUME_CHECK_ROOT");
            if (!string.IsNullOrWhiteSpace(crossBase))
            {
                crossBase = Path.GetFullPath(crossBase);
                if (!Path.IsPathFullyQualified(crossBase) || FileOperations.Same(Path.GetPathRoot(crossBase), Path.GetPathRoot(fixture)))
                    throw new IOException("Cross volume checks require an explicit fixture base on another local drive.");
                Directory.CreateDirectory(crossBase);
                string crossFixture = Path.Combine(crossBase, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(crossFixture);
                try
                {
                    using var cross = new FileOperations(path => FileOperations.IsInside(path, fixture) || FileOperations.IsInside(path, crossFixture));
                    List<ShellChange> CrossRun(ShellRequest request) => cross.ExecuteAsync([request], 0).GetAwaiter().GetResult();
                    bool CrossUndo() => cross.UndoAsync(0, _ => false).GetAwaiter().GetResult();
                    string crossSource = CrossRun(new(FileAction.Copy, original, target, "跨盘来源.txt"))[0].Actual!;
                    var crossMoved = CrossRun(new(FileAction.Move, crossSource, crossFixture));
                    Check("cross volume move reports its completed destination", crossMoved.Count == 1 && FileOperations.Same(crossMoved[0].Actual, Path.Combine(crossFixture, "跨盘来源.txt")));
                    Check("cross volume move removes source and retains exact content", !File.Exists(crossSource) && File.ReadAllText(crossMoved[0].Actual!) == File.ReadAllText(original));
                    Check("cross volume move undo restores its original drive", CrossUndo() && File.Exists(crossSource) && !File.Exists(crossMoved[0].Actual));
                    Check("earlier copy undo remains valid after a cross volume round trip", CrossUndo() && !File.Exists(crossSource) && File.Exists(original));
                    var crossBatch = cross.ExecuteAsync(bulkFiles.GetRange(0, 2).ConvertAll(path => new ShellRequest(FileAction.Move, path, crossFixture)), 0).GetAwaiter().GetResult();
                    Check("cross volume batch reports both completed source deletions", crossBatch.Count == 2 && !File.Exists(bulkFiles[0]) && !File.Exists(bulkFiles[1]) && Directory.GetFiles(crossFixture).Length == 2);
                    Check("cross volume batch undo restores all original contents", CrossUndo() && File.ReadAllText(bulkFiles[0]) == "批量内容 0" && File.ReadAllText(bulkFiles[1]) == "批量内容 1" && Directory.GetFiles(crossFixture).Length == 0);
                    string treeSource = CrossRun(new(FileAction.Copy, bulkFolders[0], target))[0].Actual!;
                    var crossTree = CrossRun(new(FileAction.Move, treeSource, crossFixture));
                    Check("cross volume folder move preserves nested content", crossTree.Count == 1 && !Directory.Exists(treeSource) && File.ReadAllText(Path.Combine(crossTree[0].Actual!, "内层", "资料.txt")) == "目录甲");
                    Check("cross volume folder undo restores only its original tree", CrossUndo() && File.ReadAllText(Path.Combine(treeSource, "内层", "资料.txt")) == "目录甲" && !Directory.Exists(crossTree[0].Actual));
                    Check("copied tree undo remains valid after a cross volume round trip", CrossUndo() && !Directory.Exists(treeSource) && Directory.Exists(bulkFolders[0]));
                    performance.Add(new { crossVolumeSource = Path.GetPathRoot(fixture), crossVolumeDestination = Path.GetPathRoot(crossFixture), crossVolumeChecks = 9 });
                }
                finally { FileOperations.DeleteJournalDirectory(crossFixture, crossBase); }
            }
            string caseName = "CaseSensitiveName.TXT"; string caseOriginal = Path.Combine(fixture, caseName);
            File.WriteAllText(caseOriginal, "大小写改名验证");
            Run(new(FileAction.Rename, caseOriginal, Name: "casesensitivename.txt"));
            Check("case only rename updates exact display spelling", Array.Exists(Directory.GetFiles(fixture), path => string.Equals(Path.GetFileName(path), "casesensitivename.txt", StringComparison.Ordinal)));
            Check("case only rename undo restores exact display spelling", Undo() && Array.Exists(Directory.GetFiles(fixture), path => string.Equals(Path.GetFileName(path), caseName, StringComparison.Ordinal)));
            Check("untagged external file clipboard defaults to copy", TransferFormats.PasteAction(null) == FileAction.Copy);
            Check("explicit native cut clipboard requests move", TransferFormats.PasteAction(new MemoryStream(BitConverter.GetBytes(2))) == FileAction.Move);
            Check("explicit copy clipboard preserves source", TransferFormats.PasteAction(BitConverter.GetBytes(1)) == FileAction.Copy);
            Check("truncated or ambiguous clipboard effect never implies cut", TransferFormats.PasteAction(new byte[] { 2 }) == FileAction.Copy && TransferFormats.PasteAction(BitConverter.GetBytes(3)) == FileAction.Copy);
            var clipboardSnapshot = new System.Windows.DataObject();
            clipboardSnapshot.SetData(System.Windows.DataFormats.FileDrop, new[] { original, original.ToUpperInvariant() });
            clipboardSnapshot.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(2)));
            Check("one clipboard snapshot preserves cut intent and unique file paths", TransferFormats.FilePaths(clipboardSnapshot.GetData(System.Windows.DataFormats.FileDrop)).Length == 1 && TransferFormats.PasteAction(clipboardSnapshot.GetData("Preferred DropEffect")) == FileAction.Move);
            var optimizedMove = new System.Windows.DataObject();
            TransferFormats.PrepareManagedTransfer(optimizedMove); TransferFormats.CompleteManagedTransfer(optimizedMove, FileAction.Move, true);
            Check("a target managed move never asks the Shell source to delete originals", TransferFormats.Effect(optimizedMove.GetData("Performed DropEffect")) == 0);
            Check("a managed cut paste reports logical move and paste completion", TransferFormats.Effect(optimizedMove.GetData("Logical Performed DropEffect")) == 2 && TransferFormats.Effect(optimizedMove.GetData("Paste Succeeded")) == 2);
            Check("optimized external move is recognized when native drag returns none", TransferFormats.CompletedExternalDrop(optimizedMove, System.Windows.DragDropEffects.None));
            var canceledDrop = new System.Windows.DataObject(); TransferFormats.PrepareManagedTransfer(canceledDrop);
            Check("a canceled drag without a logical result remains canceled", !TransferFormats.CompletedExternalDrop(canceledDrop, System.Windows.DragDropEffects.None));
            var optimizedCopy = new System.Windows.DataObject(); TransferFormats.CompleteManagedTransfer(optimizedCopy, FileAction.Copy);
            Check("copy feedback preserves copy semantics without a cut completion", TransferFormats.Effect(optimizedCopy.GetData("Performed DropEffect")) == 1 && TransferFormats.Effect(optimizedCopy.GetData("Logical Performed DropEffect")) == 1 && !optimizedCopy.GetDataPresent("Paste Succeeded"));
            Check("drop rejects moving a folder into itself or its descendant", !TransferFormats.CanDrop([target], target, false) && !TransferFormats.CanDrop([target], Path.Combine(target, "child"), true));
            Check("same folder move is a no-op while same folder copy remains available", !TransferFormats.CanDrop([original], fixture, false) && TransferFormats.CanDrop([original], fixture, true));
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
            string preservedNeighbor = Path.Combine(target, "尾分隔符操作后应保留.txt"); File.WriteAllText(preservedNeighbor, "保留邻居");
            var trailingFolderCopy = Run(new(FileAction.Copy, tree + Path.DirectorySeparatorChar, target));
            Check("trailing directory separator retains the actual copied folder identity", trailingFolderCopy.Count == 1 && FileOperations.Same(trailingFolderCopy[0].Actual, Path.Combine(target, Path.GetFileName(tree))));
            Check("trailing separator copy undo preserves unrelated destination files", Undo() && Directory.Exists(target) && File.ReadAllText(preservedNeighbor) == "保留邻居" && !Directory.Exists(Path.Combine(target, Path.GetFileName(tree))));
            Check("shell namespace restore identities are safe to compare with filesystem selections", !FileOperations.Same("::{645FF040-5081-101B-9F08-00AA002F954E}\\item", original) && !FileOperations.IsInside("::{645FF040-5081-101B-9F08-00AA002F954E}\\item", fixture));
            bool rejected = false;
            try { Run(new(FileAction.Move, tree, Path.Combine(tree, "子目录"))); } catch (IOException) { rejected = true; }
            Check("move into own descendant is rejected", rejected && File.Exists(Path.Combine(tree, "子目录", "资料.txt")));
            var preferences = new Preferences(); var comparer = new FileEntryComparer(preferences);
            Check("natural ordering puts 2 before 10", comparer.Compare(new("a", "材料2.txt", false, null), new("b", "材料10.txt", false, null)) < 0);
            preferences.SortDescending = true;
            Check("an in progress sort keeps its original preference snapshot", comparer.Compare(new("a", "材料2.txt", false, null), new("b", "材料10.txt", false, null)) < 0);
            comparer = new FileEntryComparer(preferences);
            Check("a new descending sort reverses natural filename order", comparer.Compare(new("a", "材料2.txt", false, null), new("b", "材料10.txt", false, null)) > 0);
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
            string guardedRoot = Path.Combine(fixture, "清理范围根"); Directory.CreateDirectory(guardedRoot); File.WriteAllText(Path.Combine(guardedRoot, "保留.txt"), "范围根不可删除");
            bool guardedRootRejected = false;
            try { FileOperations.DeleteJournalDirectory(guardedRoot + Path.DirectorySeparatorChar, guardedRoot); } catch (IOException) { guardedRootRejected = true; }
            Check("trailing separator cannot bypass the journal root guard", guardedRootRejected && File.Exists(Path.Combine(guardedRoot, "保留.txt")));
            string markedRoot = Path.Combine(fixture, "独立项目"); Directory.CreateDirectory(markedRoot); File.WriteAllText(Path.Combine(markedRoot, ".foldertrail-project"), "");
            string projectApp = Path.Combine(markedRoot, "app"); Directory.CreateDirectory(projectApp);
            Check("development app uses its explicitly marked parent", FileOperations.Same(Paths.ResolveProjectRoot(projectApp), markedRoot));
            string copiedApp = Path.Combine(markedRoot, "artifacts", "复制的便携版"); Directory.CreateDirectory(copiedApp);
            Check("portable copy never inherits an unrelated ancestor project", FileOperations.Same(Paths.ResolveProjectRoot(copiedApp), copiedApp));
            void Link(string path, string destination, string description = "")
                => ShellLinks.Create(path, destination, description);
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
                string junction = Path.Combine(fixture, "目录联接自检");
                var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{target}\"") { UseShellExecute = false, CreateNoWindow = true });
                mklink?.WaitForExit(5000);
                if (Directory.Exists(junction))
                {
                    try
                    {
                        Check("junction reparse point metadata is classified as unsupported link", AccessPolicy.TryReadMetadata(junction, out var jMeta) && jMeta.IsUnsupportedReparse);
                        Check("directory junction remains rejected by local access policy", !AccessPolicy.IsPlainLocalPath(junction) && !AccessPolicy.IsPlainLocalPath(Path.Combine(junction, "child.txt")));
                        Check("directory junction signature does not recurse into linked target", FileOperations.Signature(junction)?.StartsWith("unverified:", StringComparison.Ordinal) == true);
                    }
                    finally { Directory.Delete(junction); }
                }
                string customFolder = Path.Combine(fixture, "自定义图标目录");
                Directory.CreateDirectory(customFolder);
                string desktopIni = Path.Combine(customFolder, "desktop.ini");
                File.WriteAllText(desktopIni, "[.ShellClassInfo]\r\nIconResource=%SystemRoot%\\System32\\SHELL32.dll,43\r\n");
                File.SetAttributes(desktopIni, FileAttributes.Hidden | FileAttributes.System);
                File.SetAttributes(customFolder, FileAttributes.Directory | FileAttributes.ReadOnly);
                try
                {
                    Check("plain folder uses fast extension cache without exact probe", !ShellIcons.NeedsExactIcon(target, true, (uint)File.GetAttributes(target), false));
                    Check("custom desktop.ini folder is flagged for exact icon loading", ShellIcons.NeedsExactIcon(customFolder, true, (uint)File.GetAttributes(customFolder), false));
                    Check("shortcut file is flagged for exact icon loading", ShellIcons.NeedsExactIcon(link, false, (uint)File.GetAttributes(link), false));
                    Check("cloud placeholder file never triggers exact shell icon probe", !ShellIcons.NeedsExactIcon(link, false, (uint)File.GetAttributes(link), true));
                    var exactFolderIcon = ShellIcons.ForExactAsync(customFolder, Directory.GetLastWriteTimeUtc(customFolder), default).GetAwaiter().GetResult();
                    var exactLinkIcon = ShellIcons.ForExactAsync(link, File.GetLastWriteTimeUtc(link), default).GetAwaiter().GetResult();
                    Check("exact shell icon extractor returns frozen bitmaps for custom folders and shortcuts", exactFolderIcon is { IsFrozen: true } && exactLinkIcon is { IsFrozen: true });
                }
                finally
                {
                    File.SetAttributes(customFolder, FileAttributes.Directory);
                    File.SetAttributes(desktopIni, FileAttributes.Normal);
                }
                string occupied = Path.Combine(fixture, Demo.ShortcutName + ".lnk"); Link(occupied, target, "原有入口，保持不动");
                string managed = Demo.CreateShortcut(fixture);
                Check("test shortcut preserves an unrelated existing name", !FileOperations.Same(managed, occupied) && FileOperations.Same(DesktopResolver.ResolveShortcut(occupied)?.Path, target));
                Check("new test shortcut points at portable project test tree", FileOperations.Same(DesktopResolver.ResolveShortcut(managed)?.Path, Paths.DemoRoot));
                Link(managed, Path.Combine(fixture, "旧项目位置"), "FolderTrail 专用测试目录");
                string repaired = Demo.CreateShortcut(fixture);
                Check("owned shortcut repairs a stale target without adding duplicates", FileOperations.Same(repaired, managed) && FileOperations.Same(DesktopResolver.ResolveShortcut(repaired)?.Path, Paths.DemoRoot));
                Check("native GBK pinyin initials resolve Chinese project folder names",
                    FolderTrail.Core.EntryFilter.Matches("01 项目资料", "xmzl", ChineseInitials.Resolve) &&
                    FolderTrail.Core.EntryFilter.Matches("01 研究计划", "yjjh", ChineseInitials.Resolve) &&
                    FolderTrail.Core.EntryFilter.Matches("径览测试资料", "jlcszl", ChineseInitials.Resolve) &&
                    FolderTrail.Core.EntryFilter.Matches("01 第一轮材料", "dylcl", ChineseInitials.Resolve) &&
                    FolderTrail.Core.EntryFilter.Matches("02 阅读与笔记", "ydybj", ChineseInitials.Resolve) &&
                    !FolderTrail.Core.EntryFilter.Matches("01 项目资料", "yjjh", ChineseInitials.Resolve));
            }
            finally { AccessPolicy.Current = oldPolicy; }
            Write(null); return 0;
        }
        catch (Exception error) { Write(error.ToString()); return 1; }
        void Write(string? error)
        {
            Directory.CreateDirectory(Path.Combine(Paths.ProjectRoot, "artifacts"));
            File.WriteAllText(Path.Combine(Paths.ProjectRoot, "artifacts", "shell-checks.json"), JsonSerializer.Serialize(new { build = CheckBuild.Identity, recordedAtUtc = DateTimeOffset.UtcNow, fixture, checks, performance, error }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }
}
