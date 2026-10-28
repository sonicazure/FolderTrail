using System;
using System.IO;
using System.Collections.Specialized;
using System.Linq;

namespace FolderTrail;

internal static class TransferFormats
{
    internal static string[] FilePaths(object? raw) => (raw switch
    {
        string[] array => array,
        StringCollection collection => collection.Cast<string>().ToArray(),
        _ => Array.Empty<string>()
    }).Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    // An untagged file clipboard is a copy. Only an explicit Shell MOVE marks a cut.
    internal static FileAction PasteAction(object? preferredEffect)
    {
        ReadOnlySpan<byte> bytes = preferredEffect switch
        {
            MemoryStream stream => stream.ToArray(),
            byte[] array => array,
            _ => []
        };
        return bytes.Length >= 4 && BitConverter.ToUInt32(bytes) == 2 ? FileAction.Move : FileAction.Copy;
    }
}
