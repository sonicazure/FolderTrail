using System;
using System.IO;

namespace FolderTrail;

internal static class TransferFormats
{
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
