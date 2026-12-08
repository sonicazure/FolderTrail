using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace FolderTrail;

internal readonly record struct FolderSort(string By, bool Descending, bool ManualFoldersFirst, string[]? ManualOrder)
{
    internal static FolderSort Capture(Preferences settings, string? folder)
    {
        string[]? order = null;
        if (folder != null && settings.ManualOrders.Count != 0)
            settings.ManualOrders.TryGetValue(FolderTrail.ManualOrder.Key(folder), out order);
        return new(settings.SortBy, settings.SortDescending, settings.ManualFoldersFirst, order);
    }
}

internal sealed class FileEntryComparer : IComparer<FileEntry>
{
    private readonly string _sortBy;
    private readonly bool _descending, _foldersFirst;
    private readonly Dictionary<string, int>? _manual;
    internal FileEntryComparer(Preferences preferences, string? folder = null)
        : this(FolderSort.Capture(preferences, folder)) { }

    internal FileEntryComparer(FolderSort sort)
    {
        _sortBy = sort.By;
        _descending = sort.Descending;
        if (sort.ManualOrder is { } order)
        {
            _manual = new(order.Length, StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < order.Length; index++)
            {
                if (!string.IsNullOrWhiteSpace(order[index])) _manual.TryAdd(order[index], index);
            }
        }
        _foldersFirst = _manual == null || sort.ManualFoldersFirst;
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
            "Type" when !first.IsDirectory => CultureInfo.CurrentCulture.CompareInfo.Compare(
                Path.GetExtension(first.Name.AsSpan()), Path.GetExtension(second.Name.AsSpan()), CompareOptions.IgnoreCase),
            _ => 0
        };
        if (order == 0) order = StrCmpLogicalW(first.Name, second.Name);
        return _descending ? -Math.Sign(order) : Math.Sign(order);
    }
}
