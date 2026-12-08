using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FolderTrail;

internal sealed record ManualPlacement(string Folder, string[] BeforeNames, int Index);
internal static class ManualOrder
{
    private const string DemoPrefix = "@demo/";
    internal static string Key(string folder) => FileOperations.IsInside(folder, Paths.DemoRoot)
        ? DemoPrefix + Path.GetRelativePath(Paths.DemoRoot, folder).Replace('\\', '/')
        : Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
    private static string Resolve(string key) => key.StartsWith(DemoPrefix, StringComparison.Ordinal) ? Path.GetFullPath(Path.Combine(Paths.DemoRoot, key[DemoPrefix.Length..].Replace('/', Path.DirectorySeparatorChar))) : key;
    internal static Dictionary<string, string[]> Copy(Dictionary<string, string[]>? source) => source == null ? new(StringComparer.OrdinalIgnoreCase) : source.ToDictionary(pair => pair.Key, pair => pair.Value == null ? [] : (string[])pair.Value.Clone(), StringComparer.OrdinalIgnoreCase);
    internal static string[] Insert(string[] current, string[] moving, string[] before, int index)
    {
        var selected = new HashSet<string>(moving, StringComparer.OrdinalIgnoreCase);
        var remaining = new List<string>(current.Length);
        var positions = new Dictionary<string, int>(current.Length, StringComparer.OrdinalIgnoreCase);
        foreach (string name in current)
        {
            if (!selected.Contains(name) && positions.TryAdd(name, remaining.Count))
                remaining.Add(name);
        }

        int at = remaining.Count;
        for (int position = Math.Clamp(index, 0, before.Length); position < before.Length; position++)
        {
            if (positions.TryGetValue(before[position], out int anchor))
            {
                at = anchor;
                break;
            }
        }
        remaining.InsertRange(at, moving.Distinct(StringComparer.OrdinalIgnoreCase));
        return remaining.ToArray();
    }
    internal static bool Same(Dictionary<string, string[]> first, Dictionary<string, string[]> second) => first.Count == second.Count && first.All(pair => second.TryGetValue(pair.Key, out var other) && pair.Value.SequenceEqual(other, StringComparer.OrdinalIgnoreCase));
    internal static HashSet<string> ChangedKeys(Dictionary<string, string[]> before, Dictionary<string, string[]> after) => before.Keys.Concat(after.Keys).Where(key => !before.TryGetValue(key, out var first) || !after.TryGetValue(key, out var second) || !first.SequenceEqual(second, StringComparer.OrdinalIgnoreCase)).ToHashSet(StringComparer.OrdinalIgnoreCase);
    internal static void ApplyChanges(Preferences draft, IEnumerable<ShellChange> changes)
    {
        foreach (var change in changes)
        {
            if (change.Actual == null || change.Action is not (FileAction.Move or FileAction.Rename or FileAction.Copy)) continue;
            string? oldParent = Path.GetDirectoryName(change.Original), newParent = Path.GetDirectoryName(change.Actual);
            if (change.Action != FileAction.Copy && oldParent != null && newParent != null && FileOperations.Same(oldParent, newParent) && draft.ManualOrders.TryGetValue(Key(oldParent), out var names))
                draft.ManualOrders[Key(oldParent)] = names.Select(name => string.Equals(name, Path.GetFileName(change.Original), StringComparison.OrdinalIgnoreCase) ? Path.GetFileName(change.Actual) : name).ToArray();
            if (!Directory.Exists(change.Actual)) continue;
            foreach (var pair in draft.ManualOrders.ToArray())
            {
                string resolved;
                try { resolved = Resolve(pair.Key); } catch (ArgumentException) { continue; }
                if (!FileOperations.IsInside(resolved, change.Original)) continue;
                string newFolder = Path.Combine(change.Actual, Path.GetRelativePath(change.Original, resolved));
                draft.ManualOrders[Key(newFolder)] = (string[])pair.Value.Clone();
                if (change.Action != FileAction.Copy && !string.Equals(Key(newFolder), pair.Key, StringComparison.OrdinalIgnoreCase)) draft.ManualOrders.Remove(pair.Key);
            }
        }
    }
    internal static void Place(Preferences draft, ManualPlacement placement, string[] movedNames)
    {
        var entries = Directory.EnumerateFileSystemEntries(placement.Folder, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, RecurseSubdirectories = false })
            .Where(AccessPolicy.Allows).Select(path => new FileEntry(path, Path.GetFileName(path), Directory.Exists(path), null)).ToList();
        entries.Sort(new FileEntryComparer(draft, placement.Folder));
        var existing = entries.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] moving = movedNames.Where(existing.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // The visible snapshot is authoritative even when it was sorted by size or modification time.
        // Fresh arrivals follow it; switching to manual order must not reshuffle untouched items.
        string[] current = placement.BeforeNames.Where(existing.Contains).Concat(entries.Select(entry => entry.Name)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string[] ordered = Insert(current, moving, placement.BeforeNames, placement.Index);
        if (draft.ManualFoldersFirst)
        {
            var folders = entries.Where(entry => entry.IsDirectory).Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            ordered = ordered.OrderBy(name => folders.Contains(name) ? 0 : 1).ToArray();
        }
        draft.ManualOrders[Key(placement.Folder)] = ordered;
    }
}
