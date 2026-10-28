using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace FolderTrail;

internal sealed class FileEntryComparer : IComparer<FileEntry>
{
    private readonly string _sortBy;
    private readonly bool _descending, _foldersFirst;
    private readonly Dictionary<string, int>? _manual;
    internal FileEntryComparer(Preferences preferences, string? folder = null)
    {
        _sortBy = preferences.SortBy; _descending = preferences.SortDescending;
        if (folder != null && preferences.ManualOrders.TryGetValue(ManualOrder.Key(folder), out var order))
        {
            _manual = new(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < order.Length; index++) if (!string.IsNullOrWhiteSpace(order[index])) _manual.TryAdd(order[index], index);
        }
        _foldersFirst = _manual == null || preferences.ManualFoldersFirst;
    }
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int StrCmpLogicalW(string first, string second);
    public int Compare(FileEntry? first, FileEntry? second)
    {
        if (ReferenceEquals(first, second)) return 0;
        if (first == null) return -1; if (second == null) return 1;
        if (_foldersFirst && first.IsDirectory != second.IsDirectory) return first.IsDirectory ? -1 : 1;
        if (_manual != null)
        {
            int firstRank = _manual.GetValueOrDefault(first.Name, int.MaxValue), secondRank = _manual.GetValueOrDefault(second.Name, int.MaxValue);
            return firstRank != secondRank ? firstRank.CompareTo(secondRank) : Math.Sign(StrCmpLogicalW(first.Name, second.Name));
        }
        int order = _sortBy switch
        {
            "Modified" => first.Modified.CompareTo(second.Modified),
            "Size" when !first.IsDirectory => first.Length.CompareTo(second.Length),
            "Type" when !first.IsDirectory => StringComparer.CurrentCultureIgnoreCase.Compare(Path.GetExtension(first.Name), Path.GetExtension(second.Name)),
            _ => StrCmpLogicalW(first.Name, second.Name)
        };
        if (order == 0) order = StrCmpLogicalW(first.Name, second.Name);
        return _descending ? -Math.Sign(order) : Math.Sign(order);
    }
}
