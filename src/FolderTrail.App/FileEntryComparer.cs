using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace FolderTrail;

internal sealed class FileEntryComparer(Preferences preferences) : IComparer<FileEntry>
{
    private readonly string _sortBy = preferences.SortBy;
    private readonly bool _descending = preferences.SortDescending;
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int StrCmpLogicalW(string first, string second);
    public int Compare(FileEntry? first, FileEntry? second)
    {
        if (ReferenceEquals(first, second)) return 0;
        if (first == null) return -1; if (second == null) return 1;
        if (first.IsDirectory != second.IsDirectory) return first.IsDirectory ? -1 : 1;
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
