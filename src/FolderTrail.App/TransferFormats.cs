using System;
using System.IO;
using System.Collections.Specialized;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;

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
        => Effect(preferredEffect) == 2 ? FileAction.Move : FileAction.Copy;
    internal static uint Effect(object? raw)
    {
        ReadOnlySpan<byte> bytes = raw switch
        {
            MemoryStream stream => stream.ToArray(),
            byte[] array => array,
            _ => []
        };
        return bytes.Length >= 4 ? BitConverter.ToUInt32(bytes) : 0;
    }
    internal static string[] DropPaths(IDataObject data)
    {
        try { return data.GetDataPresent(DataFormats.FileDrop, false) ? FilePaths(data.GetData(DataFormats.FileDrop, false)) : []; }
        catch (Exception error) when (error is COMException or InvalidOperationException or NotSupportedException or ArgumentException) { Paths.Log("Drop paths: " + error.Message); return []; }
    }
    internal static bool CanDrop(string[] paths, string target, bool copy, bool allowReorder = false)
    {
        try
        {
            if (paths.Length == 0 || !Path.IsPathFullyQualified(target) || paths.Any(path => !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal))) return false;
            if (paths.Any(path => FileOperations.IsInside(target, path))) return false;
            return allowReorder || copy || paths.Any(path => !FileOperations.Same(Path.GetDirectoryName(path), target));
        }
        catch (ArgumentException) { return false; }
    }
    internal static void PrepareManagedTransfer(IDataObject data) => Feedback(data, "Performed DropEffect", 0);
    internal static void CompleteManagedTransfer(IDataObject data, FileAction action, bool paste = false)
    {
        uint effect = action == FileAction.Copy ? 1u : 2u;
        // The target owns the complete move. Performed NONE prevents a Shell source deleting it again.
        Feedback(data, "Performed DropEffect", action == FileAction.Copy ? 1u : 0u);
        Feedback(data, "Logical Performed DropEffect", effect);
        if (paste && action == FileAction.Move) Feedback(data, "Paste Succeeded", 2);
    }
    internal static bool CompletedExternalDrop(IDataObject data, DragDropEffects returnedEffect)
    {
        if (returnedEffect != DragDropEffects.None) return true;
        try { return (Effect(data.GetData("Logical Performed DropEffect", false)) & 3) != 0; }
        catch (Exception error) when (error is COMException or InvalidOperationException or NotSupportedException or ArgumentException) { Paths.Log("Drop outcome: " + error.Message); return false; }
    }
    private static void Feedback(IDataObject data, string format, uint effect)
    {
        try { data.SetData(format, new MemoryStream(BitConverter.GetBytes(effect))); }
        catch (Exception error) when (error is COMException or InvalidOperationException or NotSupportedException or ArgumentException) { Paths.Log("Transfer feedback: " + error.Message); }
    }
}
