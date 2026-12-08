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

internal sealed record UndoRebase(UndoStep Previous, string? ContentBefore);
internal sealed class UndoStep(ShellChange change, string? signature, string? targetBackup, string? sourceBackup, List<UndoRebase> rebases)
{
    internal Func<bool>? CustomUndo { get; init; }
    internal ShellChange Change { get; } = change;
    internal string? Signature { get; set; } = signature;
    internal string? TargetBackup { get; } = targetBackup;
    internal string? SourceBackup { get; } = sourceBackup;
    internal List<UndoRebase> Rebases { get; } = rebases;
}
internal sealed class FileOperations : IDisposable
{
    private readonly Lazy<ShellWorker> _worker = new(() => new ShellWorker());
    private readonly Func<string, bool> _allowed;
    private readonly Stack<List<UndoStep>> _undo = new();
    private readonly string _journalRoot = Path.Combine(Paths.Data, "undo", Guid.NewGuid().ToString("N"));
    private int _undoCount;
    internal int UndoCount => Volatile.Read(ref _undoCount);
    internal List<ShellChange> LastUndone { get; } = [];
    internal FileOperations(Func<string, bool> allowed) => _allowed = allowed;
    internal Task<List<ShellChange>> ExecuteAsync(IReadOnlyList<ShellRequest> requests, nint owner) => _worker.Value.Run(() => Execute(requests, owner));
    internal Task DrainAsync() => _worker.IsValueCreated ? _worker.Value.Run(() => true) : Task.CompletedTask;
    internal Task RecordOrderUndoAsync(string folder, Func<bool> undo, bool attach) => _worker.Value.Run(() =>
    {
        var step = new UndoStep(new(FileAction.Arrange, folder, null, null, 0), null, null, null, []) { CustomUndo = undo };
        if (attach && _undo.TryPeek(out var transaction)) transaction.Insert(0, step);
        else _undo.Push([step]);
        Volatile.Write(ref _undoCount, _undo.Count);
        return true;
    });
    private List<ShellChange> Execute(IReadOnlyList<ShellRequest> requests, nint owner)
    {
        var steps = new List<UndoStep>(); var completed = new List<ShellChange>();
        try
        {
            requests = requests.Select(raw =>
            {
                if (!_allowed(raw.Source) || (raw.Destination != null && !_allowed(raw.Destination))) throw new IOException(I18n.T("error.locationUnsupported"));
                var normalized = raw with { Source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw.Source)), Destination = raw.Destination == null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(raw.Destination)) };
                if (normalized.Action != FileAction.NewFolder && Same(normalized.Source, Path.GetPathRoot(normalized.Source))) throw new IOException(I18n.T("error.wholeDriveUnsupported"));
                return normalized;
            }).ToArray();
            var batch = TryExecuteIndependentBatch(requests, owner, steps);
            if (batch != null) return batch;
            foreach (var raw in requests)
            {
                var request = raw;
                if (!_allowed(request.Source) || (request.Destination != null && !_allowed(request.Destination))) throw new IOException(I18n.T("error.locationOutOfScope"));
                string? expected = request.Action switch
                {
                    FileAction.Copy or FileAction.Move => Path.Combine(request.Destination!, request.Name ?? Path.GetFileName(request.Source)),
                    FileAction.Rename => Path.Combine(Path.GetDirectoryName(request.Source)!, request.Name!),
                    FileAction.NewFolder => Path.Combine(request.Source, request.Name!),
                    _ => null
                };
                if (expected != null && !_allowed(expected)) throw new IOException(I18n.T("error.targetNotAllowed"));
                if (request.Action == FileAction.Move && Same(request.Source, expected)) continue;
                if (request.Action == FileAction.Copy && Same(request.Source, expected))
                {
                    string name = FreeCopyName(request.Source, request.Destination!);
                    request = request with { Name = name }; expected = Path.Combine(request.Destination!, name);
                }
                if (request.Destination != null && Directory.Exists(request.Source) && IsInside(request.Destination, request.Source)) throw new IOException(I18n.T("error.folderIntoSelf"));
                var rebases = CaptureRebases(request, expected, steps);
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
                        steps.Add(new(change, change.Action == FileAction.Recycle ? null : Signature(change.Actual), replaced ? targetBackup : null, replaced ? sourceBackup : null, rebases)); completed.Add(change);
                    }
                    if (changes.Count == 0 && expected != null && Exists(expected) && (!existed || beforeSignature != Signature(expected) || (request.Action == FileAction.Move && !Exists(request.Source))))
                    {
                        var merged = new ShellChange(request.Action, request.Source, expected, null, 0);
                        steps.Add(new(merged, Signature(expected), targetBackup, sourceBackup, rebases)); completed.Add(merged);
                    }
                }
                catch
                {
                    // A canceled directory transfer may already have transferred some children.
                    if (expected != null && Exists(expected) && (!existed || targetBackup != null))
                    {
                        var partial = new ShellChange(request.Action, request.Source, expected, null, unchecked((int)0x800704C7));
                        steps.Add(new(partial, Signature(expected), targetBackup, sourceBackup, rebases));
                    }
                    throw;
                }
            }
            return completed;
        }
        finally
        {
            if (steps.Count > 0) _undo.Push(steps);
            Volatile.Write(ref _undoCount, _undo.Count);
        }
    }
    private List<UndoRebase> CaptureRebases(ShellRequest request, string? expected, List<UndoStep> current)
    {
        bool Related(string first, string second) => IsInside(first, second) || IsInside(second, first);
        bool Mutates(string path) =>
            ((request.Action is FileAction.Move or FileAction.Rename or FileAction.Recycle) && Related(path, request.Source)) ||
            (expected != null && Related(path, expected));
        return CaptureRebases(Mutates, current);
    }
    private List<ShellChange>? TryExecuteIndependentBatch(IReadOnlyList<ShellRequest> requests, nint owner, List<UndoStep> steps)
    {
        if (requests.Count < 2) return null;
        var action = requests[0].Action;
        if (action is not (FileAction.Copy or FileAction.Move or FileAction.Recycle) || requests.Any(request => request.Action != action || request.Name != null)) return null;
        string? parent = Path.GetDirectoryName(requests[0].Source);
        if (parent == null || requests.Any(request => !Same(Path.GetDirectoryName(request.Source), parent)) || requests.Select(request => Path.GetFullPath(request.Source)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != requests.Count) return null;
        var destinations = new List<string>();
        foreach (var request in requests)
        {
            if (!_allowed(request.Source) || !Exists(request.Source)) return null;
            if (action != FileAction.Recycle)
            {
                if (request.Destination == null || !_allowed(request.Destination) || !Same(request.Destination, requests[0].Destination)) return null;
                string expected = Path.Combine(request.Destination, Path.GetFileName(request.Source));
                if (!_allowed(expected) || Exists(expected) || Same(expected, request.Source) || (Directory.Exists(request.Source) && IsInside(request.Destination, request.Source))) return null;
                destinations.Add(expected);
            }
        }
        var changedPaths = (action == FileAction.Copy ? destinations : requests.Select(request => request.Source).Concat(destinations)).ToArray();
        var rebases = CaptureRebases(path => changedPaths.Any(changed => IsInside(path, changed) || IsInside(changed, path)), steps);
        var changes = ShellInterop.Perform(requests, owner);
        for (int index = 0; index < changes.Count; index++)
        {
            var change = changes[index];
            steps.Add(new(change, action == FileAction.Recycle ? null : Signature(change.Actual), null, null, index == 0 ? rebases : []));
        }
        return changes;
    }
    private List<UndoRebase> CaptureRebases(Func<string, bool> mutates, List<UndoStep> current)
    {
        var result = new List<UndoRebase>();
        foreach (var group in _undo.SelectMany(transaction => transaction).Concat(current)
            .Where(step => step.Change.Actual != null && step.Signature != null && mutates(step.Change.Actual))
            .GroupBy(step => (Path.GetFullPath(step.Change.Actual!).ToUpperInvariant(), step.Signature)))
        {
            string path = group.First().Change.Actual!;
            if (!MatchesSignature(path, group.Key.Signature)) continue;
            // Only chained mutations need a content snapshot. Ordinary large-file operations stay metadata-only.
            string? content = Signature(path, true);
            if (content == null || !content.StartsWith("content:", StringComparison.Ordinal) || !MatchesSignature(path, group.Key.Signature)) continue;
            result.AddRange(group.Select(previous => new UndoRebase(previous, content)));
        }
        return result;
    }
    private string Backup(string path, nint owner)
    {
        string directory = Path.Combine(_journalRoot, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var copied = ShellInterop.Perform([new(FileAction.Copy, path, directory)], owner);
        if (copied.Count != 1 || copied[0].Actual == null) throw new IOException(I18n.T("error.undoBackupFailed"));
        return copied[0].Actual!;
    }
    internal Task<bool> UndoAsync(nint owner, Func<string, bool> confirm) => _worker.Value.Run(() => Undo(owner, confirm));
    private bool Undo(nint owner, Func<string, bool> confirm)
    {
        LastUndone.Clear();
        if (_undo.Count == 0) return false;
        var steps = _undo.Peek();
        for (int index = steps.Count - 1; index >= 0; index--)
        {
            var step = steps[index]; var change = step.Change;
            if (step.CustomUndo != null)
            {
                if (!step.CustomUndo()) return false;
                steps.RemoveAt(index); continue;
            }
            if (change.Action != FileAction.Recycle && !MatchesSignature(change.Actual, step.Signature) && !confirm(I18n.F("error.undoModifiedConfirm", Path.GetFileName(change.Actual) ?? ""))) return false;
            if (change.Action == FileAction.Recycle)
            {
                if (change.Recycled == null) throw new IOException(I18n.T("error.recycleNoRestoreInfo"));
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
                if (change.Actual == null || !Exists(change.Actual)) throw new IOException(I18n.T("error.undoItemMissing"));
                EnsureParent(change.Original, confirm);
                Require(ShellInterop.Perform([new(FileAction.Move, change.Actual, Path.GetDirectoryName(change.Original), Path.GetFileName(change.Original))], owner));
            }
            foreach (var group in step.Rebases.GroupBy(rebase => (rebase.Previous.Change.Actual, rebase.ContentBefore)))
            {
                string path = group.Key.Actual!;
                // Rebase only when the complete earlier content and attributes are restored.
                // This preserves warnings for unrelated or concurrent external modifications.
                if (Signature(path, true) == group.Key.ContentBefore)
                {
                    string? restoredSignature = Signature(path);
                    foreach (var rebase in group) rebase.Previous.Signature = restoredSignature;
                }
            }
            steps.RemoveAt(index);
            if (change.Action == FileAction.Move || change.Action == FileAction.Rename) LastUndone.Add(new(change.Action, change.Actual!, change.Original, null, 0));
            if (change.Action == FileAction.Recycle) LastUndone.Add(new(FileAction.Move, change.Recycled!, change.Original, null, 0));
        }
        _undo.Pop();
        Volatile.Write(ref _undoCount, _undo.Count);
        return true;
    }
    private static void Require(List<ShellChange> changes) { if (changes.Count == 0) throw new OperationCanceledException(I18n.T("error.opIncomplete")); }
    private static void EnsureParent(string path, Func<string, bool> confirm)
    {
        string parent = Path.GetDirectoryName(path)!;
        if (!Directory.Exists(parent))
        {
            if (!confirm(I18n.F("error.undoRecreateParentConfirm", parent))) throw new OperationCanceledException();
            Directory.CreateDirectory(parent);
        }
    }
    internal Task ClearAsync()
    {
        if (!_worker.IsValueCreated) return Task.CompletedTask;
        return _worker.Value.Run(() =>
        {
            _undo.Clear();
            Volatile.Write(ref _undoCount, 0);
            try { DeleteJournalDirectory(_journalRoot, Path.Combine(Paths.Data, "undo")); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Paths.Log("Undo cache cleanup: " + error.Message); }
            return true;
        });
    }
    internal static void DeleteJournalDirectory(string directory, string allowedRoot)
    {
        if (Same(directory, allowedRoot) || !IsInside(directory, allowedRoot)) throw new IOException(I18n.T("error.undoCleanupInvalid"));
        if (!Directory.Exists(directory)) return;
        void Remove(string path)
        {
            var attributes = File.GetAttributes(path);
            bool folder = (attributes & FileAttributes.Directory) != 0;
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                if (folder) Directory.Delete(path); else File.Delete(path);
                return;
            }
            if (folder) foreach (string child in Directory.EnumerateFileSystemEntries(path)) Remove(child);
            if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
            if (folder) Directory.Delete(path); else File.Delete(path);
        }
        Remove(directory);
    }
    internal static bool Same(string? first, string? second)
    {
        if (first == null || second == null) return false;
        if (!Path.IsPathFullyQualified(first) || !Path.IsPathFullyQualified(second)) return string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
        try { return string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)), StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
    }
    internal static bool IsInside(string path, string root)
    {
        if (!Path.IsPathFullyQualified(path) || !Path.IsPathFullyQualified(root)) return false;
        try { return Same(path, root) || Path.GetFullPath(path).StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase); }
        catch (ArgumentException) { return false; }
    }
    internal static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);
    internal static bool MatchesSignature(string? path, string? expected) => Signature(path, expected?.StartsWith("content:", StringComparison.Ordinal) == true) == expected;
    internal static string FreeCopyName(string source, string target)
    {
        bool folder = Directory.Exists(source); string extension = folder ? "" : Path.GetExtension(source);
        string stem = folder ? Path.GetFileName(source) : Path.GetFileNameWithoutExtension(source);
        for (int index = 1; ; index++)
        {
            string name = stem + (index == 1 ? I18n.T("error.copySuffix") : I18n.F("error.copySuffixIndexed", index)) + extension;
            if (!Exists(Path.Combine(target, name))) return name;
        }
    }
    internal static string? Signature(string? path, bool contentOnly = false)
    {
        if (path == null || !Exists(path)) return null;
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void Add(string item)
            {
                var attributes = File.GetAttributes(item);
                bool hasMeta = AccessPolicy.TryReadMetadata(item, out var metadata);
                bool directory = hasMeta ? metadata.IsDirectory : (attributes & FileAttributes.Directory) != 0;
                uint rawAttributes = hasMeta ? metadata.Attributes : (uint)attributes;
                var reparseKind = hasMeta
                    ? metadata.ReparseKind
                    : ((attributes & FileAttributes.ReparsePoint) != 0
                        ? FolderTrail.Core.ReparseKind.UnsupportedLink
                        : FolderTrail.Core.CloudPolicy.Classify(rawAttributes, 0, directory));

                hash.AppendData(Encoding.UTF8.GetBytes(Path.GetRelativePath(path, item) + ":" + rawAttributes + "\n"));
                if (reparseKind == FolderTrail.Core.ReparseKind.UnsupportedLink) throw new IOException(I18n.T("error.noRecursiveLink"));
                if (reparseKind == FolderTrail.Core.ReparseKind.CloudPlaceholder) throw new IOException(I18n.T("error.noCloudPlaceholderRead"));
                if (!contentOnly)
                {
                    if (!FileChangeStamp.TryRead(item, out string stamp)) throw new NotSupportedException();
                    hash.AppendData(Encoding.UTF8.GetBytes(stamp + "\n"));
                }
                if (directory)
                {
                    foreach (string child in Directory.EnumerateFileSystemEntries(item).Order(StringComparer.OrdinalIgnoreCase)) Add(child);
                }
                else if (contentOnly)
                {
                    using var stream = new FileStream(item, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    byte[] buffer = new byte[65536]; int count;
                    while ((count = stream.Read(buffer)) != 0) hash.AppendData(buffer.AsSpan(0, count));
                }
            }
            Add(path); return (contentOnly ? "content:" : "metadata:") + Convert.ToHexString(hash.GetHashAndReset());
        }
        catch (NotSupportedException) when (!contentOnly) { return Signature(path, true); }
        catch (IOException) { return "unverified:" + Guid.NewGuid().ToString("N"); }
        catch (UnauthorizedAccessException) { return "unverified:" + Guid.NewGuid().ToString("N"); }
    }
    public void Dispose()
    {
        if (!_worker.IsValueCreated) return;
        ClearAsync().GetAwaiter().GetResult();
        _worker.Value.Dispose();
    }
}
