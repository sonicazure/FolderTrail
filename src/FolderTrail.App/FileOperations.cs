using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace FolderTrail;

internal sealed class ShellWorker : IDisposable
{
    private readonly Dispatcher _dispatcher;
    internal ShellWorker()
    {
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true, Name = "FolderTrail Shell" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); ready.Wait(); _dispatcher = dispatcher!;
    }
    internal Task<T> Run<T>(Func<T> action) => _dispatcher.InvokeAsync(action).Task;
    public void Dispose() => _dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
}

internal sealed record UndoStep(ShellChange Change, string? Signature, string? TargetBackup, string? SourceBackup);
internal sealed class FileOperations : IDisposable
{
    private readonly ShellWorker _worker = new();
    private readonly Func<string, bool> _allowed;
    private readonly Stack<List<UndoStep>> _undo = new();
    private readonly string _journalRoot = Path.Combine(Paths.Data, "undo", Guid.NewGuid().ToString("N"));
    internal int UndoCount => _undo.Count;
    internal List<ShellChange> LastUndone { get; } = [];
    internal FileOperations(Func<string, bool> allowed) => _allowed = allowed;
    internal Task<List<ShellChange>> ExecuteAsync(IReadOnlyList<ShellRequest> requests, nint owner) => _worker.Run(() => Execute(requests, owner));
    private List<ShellChange> Execute(IReadOnlyList<ShellRequest> requests, nint owner)
    {
        var steps = new List<UndoStep>(); var completed = new List<ShellChange>();
        try
        {
            foreach (var raw in requests)
            {
                var request = raw;
                if (!_allowed(request.Source) || (request.Destination != null && !_allowed(request.Destination))) throw new IOException("此位置尚未启用，或属于暂不支持的网络、链接目录。可在设置中启用桌面文件夹接入。");
                string? expected = request.Action switch
                {
                    FileAction.Copy or FileAction.Move => Path.Combine(request.Destination!, request.Name ?? Path.GetFileName(request.Source)),
                    FileAction.Rename => Path.Combine(Path.GetDirectoryName(request.Source)!, request.Name!),
                    FileAction.NewFolder => Path.Combine(request.Source, request.Name!),
                    _ => null
                };
                if (expected != null && !_allowed(expected)) throw new IOException("目标路径不在允许的目录中。");
                if (request.Action == FileAction.Move && Same(request.Source, expected)) continue;
                if (request.Action == FileAction.Copy && Same(request.Source, expected))
                {
                    string name = FreeCopyName(request.Source, request.Destination!);
                    request = request with { Name = name }; expected = Path.Combine(request.Destination!, name);
                }
                if (request.Destination != null && Directory.Exists(request.Source) && IsInside(request.Destination, request.Source)) throw new IOException("不能把文件夹放进它自己或它的子目录。");
                string? targetBackup = null, sourceBackup = null;
                bool existed = expected != null && Exists(expected);
                string? beforeSignature = existed ? Signature(expected) : null;
                if (existed && !Same(expected, request.Source))
                {
                    targetBackup = Backup(expected!, owner);
                    if (request.Action == FileAction.Move || request.Action == FileAction.Rename) sourceBackup = Backup(request.Source, owner);
                }
                try
                {
                    var changes = ShellInterop.Perform([request], owner);
                    foreach (var change in changes)
                    {
                        bool replaced = expected != null && Same(expected, change.Actual);
                        steps.Add(new(change, Signature(change.Actual), replaced ? targetBackup : null, replaced ? sourceBackup : null)); completed.Add(change);
                    }
                    if (changes.Count == 0 && expected != null && Exists(expected) && (!existed || beforeSignature != Signature(expected) || (request.Action == FileAction.Move && !Exists(request.Source))))
                    {
                        var merged = new ShellChange(request.Action, request.Source, expected, null, 0);
                        steps.Add(new(merged, Signature(expected), targetBackup, sourceBackup)); completed.Add(merged);
                    }
                }
                catch
                {
                    // A canceled directory transfer may already have transferred some children.
                    if (expected != null && Exists(expected) && (!existed || targetBackup != null))
                    {
                        var partial = new ShellChange(request.Action, request.Source, expected, null, unchecked((int)0x800704C7));
                        steps.Add(new(partial, Signature(expected), targetBackup, sourceBackup));
                    }
                    throw;
                }
            }
            return completed;
        }
        finally { if (steps.Count > 0) _undo.Push(steps); }
    }
    private string Backup(string path, nint owner)
    {
        string directory = Path.Combine(_journalRoot, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var copied = ShellInterop.Perform([new(FileAction.Copy, path, directory)], owner);
        if (copied.Count != 1 || copied[0].Actual == null) throw new IOException("未能保留冲突项目的撤销副本，已停止本次操作。");
        return copied[0].Actual!;
    }
    internal Task<bool> UndoAsync(nint owner, Func<string, bool> confirm) => _worker.Run(() => Undo(owner, confirm));
    private bool Undo(nint owner, Func<string, bool> confirm)
    {
        LastUndone.Clear();
        if (_undo.Count == 0) return false;
        var steps = _undo.Peek();
        for (int index = steps.Count - 1; index >= 0; index--)
        {
            var step = steps[index]; var change = step.Change;
            if (change.Action != FileAction.Recycle && Signature(change.Actual) != step.Signature && !confirm("“" + Path.GetFileName(change.Actual) + "”在操作后发生了变化。继续撤销可能移动这些后来的修改；被移除的内容仍会放进回收站。是否继续？")) return false;
            if (change.Action == FileAction.Recycle)
            {
                if (change.Recycled == null) throw new IOException("回收站未提供此项目的恢复信息。");
                EnsureParent(change.Original, confirm);
                Require(ShellInterop.Perform([new(FileAction.Move, change.Recycled, Path.GetDirectoryName(change.Original), Path.GetFileName(change.Original))], owner));
            }
            else if (step.TargetBackup != null)
            {
                if (change.Actual != null && Exists(change.Actual)) Require(ShellInterop.Perform([new(FileAction.Recycle, change.Actual)], owner));
                if (step.SourceBackup != null)
                {
                    EnsureParent(change.Original, confirm);
                    Require(ShellInterop.Perform([new(FileAction.Copy, step.SourceBackup, Path.GetDirectoryName(change.Original), Path.GetFileName(change.Original))], owner));
                }
                string target = change.Actual!; EnsureParent(target, confirm);
                Require(ShellInterop.Perform([new(FileAction.Copy, step.TargetBackup, Path.GetDirectoryName(target), Path.GetFileName(target))], owner));
            }
            else if (change.Action == FileAction.Copy || change.Action == FileAction.NewFolder)
            {
                if (change.Actual != null && Exists(change.Actual)) Require(ShellInterop.Perform([new(FileAction.Recycle, change.Actual)], owner));
            }
            else
            {
                if (change.Actual == null || !Exists(change.Actual)) throw new IOException("要撤销的项目已被其他程序移走或删除。尚未更改剩余记录。");
                EnsureParent(change.Original, confirm);
                Require(ShellInterop.Perform([new(FileAction.Move, change.Actual, Path.GetDirectoryName(change.Original), Path.GetFileName(change.Original))], owner));
            }
            steps.RemoveAt(index);
            if (change.Action == FileAction.Move || change.Action == FileAction.Rename) LastUndone.Add(new(change.Action, change.Actual!, change.Original, null, 0));
            if (change.Action == FileAction.Recycle) LastUndone.Add(new(FileAction.Move, change.Recycled!, change.Original, null, 0));
        }
        _undo.Pop(); return true;
    }
    private static void Require(List<ShellChange> changes) { if (changes.Count == 0) throw new OperationCanceledException("操作未完成，仍保留可继续撤销的记录。"); }
    private static void EnsureParent(string path, Func<string, bool> confirm)
    {
        string parent = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(parent))
        {
            if (!confirm("原目录已不存在。是否重新创建“" + parent + "”以继续撤销？")) throw new OperationCanceledException();
            Directory.CreateDirectory(parent);
        }
    }
    internal Task ClearAsync() => _worker.Run(() =>
    {
        _undo.Clear();
        if (Directory.Exists(_journalRoot) && IsInside(_journalRoot, Path.Combine(Paths.Data, "undo"))) Directory.Delete(_journalRoot, true);
        return true;
    });
    internal static bool Same(string? first, string? second) => first != null && second != null && string.Equals(Path.GetFullPath(first), Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
    internal static bool IsInside(string path, string root) => Same(path, root) || Path.GetFullPath(path).StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    internal static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    internal static string FreeCopyName(string source, string target)
    {
        bool folder = Directory.Exists(source); string extension = folder ? "" : Path.GetExtension(source);
        string stem = folder ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        for (int index = 1; ; index++)
        {
            string name = stem + (index == 1 ? " - 副本" : $" - 副本 ({index})") + extension;
            if (!Exists(Path.Combine(target, name))) return name;
        }
    }
    internal static string? Signature(string? path)
    {
        if (path == null || !Exists(path)) return null;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Add(string item)
            {
                var attributes = File.GetAttributes(item);
                hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(path, item) + ":" + (int)attributes + "\n"));
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("不递归读取链接目录。");
                if (Directory.Exists(item))
                {
                    foreach (string child in Directory.EnumerateFileSystemEntries(item).Order(StringComparer.OrdinalIgnoreCase)) Add(child);
                }
                else
                {
                    using var stream = new FileStream(item, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    byte[] buffer = new byte[65536]; int count;
                    while ((count = stream.Read(buffer)) != 0) hash.AppendData(buffer.AsSpan(0, count));
                }
            }
            Add(path); return Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (IOException) { return "unverified:" + Guid.NewGuid().ToString("N"); }
        catch (UnauthorizedAccessException) { return "unverified:" + Guid.NewGuid().ToString("N"); }
    }
    public void Dispose() { ClearAsync().GetAwaiter().GetResult(); _worker.Dispose(); }
}
