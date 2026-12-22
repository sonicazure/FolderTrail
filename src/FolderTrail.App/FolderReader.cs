using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Enumeration;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FolderTrail.Core;

namespace FolderTrail;

internal readonly record struct FolderItem(string Path, string Name, FileAttributes Attributes, DateTime Modified, long Length)
{
    internal bool IsDirectory => (Attributes & FileAttributes.Directory) != 0;
}

internal static class FolderReader
{
    internal static IEnumerable<FolderItem> Enumerate(string path)
        => new FileSystemEnumerable<FolderItem>(path, (ref FileSystemEntry entry) => new(
            entry.ToFullPath(), entry.FileName.ToString(), entry.Attributes,
            entry.LastWriteTimeUtc.UtcDateTime, entry.IsDirectory ? 0 : entry.Length),
            new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                IgnoreInaccessible = false
            });

    internal static List<FileEntry>? Read(string path, FolderSort sort, bool testOnly, CancellationToken token,
        int checkDelay = 0, bool deferTypeIcons = false)
    {
        token.ThrowIfCancellationRequested();
        if (!AccessPolicy.Allows(path, testOnly) || !Directory.Exists(path)) return null;

        var entries = new List<FileEntry>();
        foreach (var item in Enumerate(path))
        {
            token.ThrowIfCancellationRequested();
            if (checkDelay > 0 && token.WaitHandle.WaitOne(checkDelay)) token.ThrowIfCancellationRequested();
            try
            {
                entries.Add(CreateEntry(item, deferTypeIcons));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // An individual entry can disappear or lose access between enumeration and shell metadata lookup.
            }
        }

        var comparer = new FileEntryComparer(sort);
        // Preserve enumeration order when Windows considers two names equal.
        var ordered = entries.OrderBy(entry => entry, Comparer<FileEntry>.Create((first, second) =>
        {
            token.ThrowIfCancellationRequested();
            return comparer.Compare(first, second);
        })).ToList();
        token.ThrowIfCancellationRequested();
        return ordered;
    }

    private static FileEntry CreateEntry(FolderItem item, bool deferTypeIcons)
    {
        uint attributes = (uint)item.Attributes;
        bool directory = item.IsDirectory;
        bool cloudPlaceholder;
        if ((item.Attributes & FileAttributes.ReparsePoint) != 0 && AccessPolicy.TryReadMetadata(item.Path, out var metadata))
        {
            attributes = metadata.Attributes;
            directory = metadata.IsDirectory;
            cloudPlaceholder = metadata.IsCloudPlaceholder;
        }
        else
        {
            cloudPlaceholder = CloudPolicy.IsCloudPlaceholderAttributes(attributes, directory);
        }

        string? shortcutTarget = null;
        string? shortcutError = null;
        if (!directory && !cloudPlaceholder && item.Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            var shortcut = DesktopResolver.ResolveShortcut(item.Path);
            if (shortcut?.Error == null) shortcutTarget = shortcut?.Path;
            else shortcutError = shortcut.Error;
        }

        bool exactIcon = ShellIcons.NeedsExactIcon(item.Path, directory, attributes, cloudPlaceholder);
        // Never wait for a cold file association on the gesture path. A normal
        // refresh keeps its existing icons, and custom icons retain their own loader.
        bool pending = false;
        System.Windows.Media.ImageSource? icon;
        if (deferTypeIcons && !directory && shortcutTarget == null && !exactIcon)
        {
            if (!ShellIcons.TryGetFileIcon(item.Path, out icon))
            {
                ShellIcons.TryGetFileIcon("", out icon);
                pending = true;
            }
        }
        else icon = ShellIcons.For(item.Path, directory, shortcutTarget != null);
        return new FileEntry(item.Path, item.Name, directory, icon, item.Modified, directory ? 0 : item.Length,
            shortcutTarget, shortcutError, cloudPlaceholder, exactIcon, pending);
    }
}

internal sealed class FolderPrefetch
{
    private const int LifetimeMilliseconds = 3000;
    private readonly object _gate = new();
    private CancellationTokenSource? _cancellation = new();
    private readonly CancellationToken _token;
    private readonly string _path;
    private readonly long _startedAt = Environment.TickCount64;
    private readonly FolderSort _sort;
    private readonly bool _testOnly;
    private volatile bool _cancelled;

    private FolderPrefetch(string path, Preferences settings)
    {
        _path = path;
        _sort = FolderSort.Capture(settings, path);
        _testOnly = settings.TestOnly;
        _token = _cancellation!.Token;
        Task = System.Threading.Tasks.Task.Run(Read);
    }

    internal Task<List<FileEntry>?> Task { get; }

    internal static FolderPrefetch Start(string path, Preferences settings) => new(path, settings);

    internal bool IsFreshFor(string path, Preferences settings)
        => !_cancelled
           && Environment.TickCount64 - _startedAt <= LifetimeMilliseconds
           && FileOperations.Same(_path, path)
           && _testOnly == settings.TestOnly
           && _sort == FolderSort.Capture(settings, path);

    internal void Cancel()
    {
        lock (_gate)
        {
            _cancelled = true;
            _cancellation?.Cancel();
        }
    }

    private List<FileEntry>? Read()
    {
        try { return FolderReader.Read(_path, _sort, _testOnly, _token, deferTypeIcons: true); }
        catch (Exception) when (_token.IsCancellationRequested) { return null; }
        catch (Exception error) { Paths.Log("Prefetch folder: " + error.Message); return null; }
        finally
        {
            lock (_gate)
            {
                _cancellation!.Dispose();
                _cancellation = null;
            }
        }
    }
}
