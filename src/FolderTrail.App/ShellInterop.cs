using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace FolderTrail;

internal enum FileAction { Copy, Move, Rename, Recycle, NewFolder, Arrange }
internal sealed record ShellRequest(FileAction Action, string Source, string? Destination = null, string? Name = null);
internal sealed record ShellChange(FileAction Action, string Original, string? Actual, string? Recycled, int Result);

internal static class ShellInterop
{
    private static readonly Guid ItemId = new("43826d1e-e718-42ee-bc55-a1e261c37bfe");
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string name, nint context, ref Guid iid, out IShellItem item);
    internal static IShellItem Item(string path) { var id = ItemId; SHCreateItemFromParsingName(path, 0, ref id, out var item); return item; }
    internal static string? Name(IShellItem? item, uint format = 0x80058000)
    {
        if (item == null) return null;
        nint pointer = 0;
        try { item.GetDisplayName(format, out pointer); return Marshal.PtrToStringUni(pointer); }
        catch (COMException) { return null; }
        finally { if (pointer != 0) Marshal.FreeCoTaskMem(pointer); }
    }
    internal static List<ShellChange> Perform(IReadOnlyList<ShellRequest> requests, nint owner, bool quiet = false)
    {
        var type = Type.GetTypeFromCLSID(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"), true)!;
        var operation = (IFileOperation)Activator.CreateInstance(type)!;
        var items = new List<IShellItem>(); var sinks = new List<ProgressSink>();
        try
        {
            Marshal.ThrowExceptionForHR(operation.SetOwnerWindow(owner));
            // Our scoped journal owns undo. Avoid adding backups and inverse operations to Explorer's global undo history.
            uint flags = 0x0200 | 0x4000;
            if (requests.Count > 0 && requests[0].Action == FileAction.Recycle) flags |= 0x00080000 | 0x0010;
            if (quiet) flags |= 0x0004 | 0x0400 | 0x00100000;
            Marshal.ThrowExceptionForHR(operation.SetOperationFlags(flags));
            foreach (var request in requests)
            {
                var source = Item(request.Source); items.Add(source);
                var sink = new ProgressSink(request); sinks.Add(sink);
                IShellItem? target = null;
                if (request.Destination != null) { target = Item(request.Destination); items.Add(target); }
                int hr = request.Action switch
                {
                    FileAction.Copy => operation.CopyItem(source, target!, request.Name, sink),
                    FileAction.Move => operation.MoveItem(source, target!, request.Name, sink),
                    FileAction.Rename => operation.RenameItem(source, request.Name!, sink),
                    FileAction.Recycle => operation.DeleteItem(source, sink),
                    FileAction.NewFolder => operation.NewItem(source, 0x10, request.Name!, null, sink),
                    _ => throw new ArgumentOutOfRangeException(nameof(requests))
                };
                Marshal.ThrowExceptionForHR(hr);
            }
            int result = operation.PerformOperations();
            var changes = new List<ShellChange>();
            foreach (var sink in sinks) if (sink.Change != null) changes.Add(sink.Change);
            // Callbacks retain successful work even when a later item was canceled.
            if (result < 0 && changes.Count == 0)
            {
                if (result == unchecked((int)0x800704C7) || result == unchecked((int)0x80004004) || result == unchecked((int)0x80270000)) throw new OperationCanceledException();
                Marshal.ThrowExceptionForHR(result);
            }
            return changes;
        }
        finally
        {
            foreach (var item in items) Marshal.ReleaseComObject(item);
            Marshal.ReleaseComObject(operation);
        }
    }
}

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellItem
{
    void BindToHandler(nint context, ref Guid handler, ref Guid iid, out nint result);
    void GetParent(out IShellItem parent);
    void GetDisplayName(uint format, out nint name);
    void GetAttributes(uint mask, out uint attributes);
    void Compare(IShellItem other, uint hint, out int order);
}

[ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperation
{
    [PreserveSig] int Advise(IFileOperationProgressSink sink, out uint cookie);
    [PreserveSig] int Unadvise(uint cookie);
    [PreserveSig] int SetOperationFlags(uint flags);
    [PreserveSig] int SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string text);
    [PreserveSig] int SetProgressDialog(nint dialog);
    [PreserveSig] int SetProperties(nint properties);
    [PreserveSig] int SetOwnerWindow(nint owner);
    [PreserveSig] int ApplyPropertiesToItem(IShellItem item);
    [PreserveSig] int ApplyPropertiesToItems([MarshalAs(UnmanagedType.IUnknown)] object items);
    [PreserveSig] int RenameItem(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, IFileOperationProgressSink sink);
    [PreserveSig] int RenameItems([MarshalAs(UnmanagedType.IUnknown)] object items, [MarshalAs(UnmanagedType.LPWStr)] string name);
    [PreserveSig] int MoveItem(IShellItem item, IShellItem target, [MarshalAs(UnmanagedType.LPWStr)] string? name, IFileOperationProgressSink sink);
    [PreserveSig] int MoveItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem target);
    [PreserveSig] int CopyItem(IShellItem item, IShellItem target, [MarshalAs(UnmanagedType.LPWStr)] string? name, IFileOperationProgressSink sink);
    [PreserveSig] int CopyItems([MarshalAs(UnmanagedType.IUnknown)] object items, IShellItem target);
    [PreserveSig] int DeleteItem(IShellItem item, IFileOperationProgressSink sink);
    [PreserveSig] int DeleteItems([MarshalAs(UnmanagedType.IUnknown)] object items);
    [PreserveSig] int NewItem(IShellItem target, uint attributes, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, IFileOperationProgressSink sink);
    [PreserveSig] int PerformOperations();
    [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
}

[ComVisible(true), Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IFileOperationProgressSink
{
    [PreserveSig] int StartOperations();
    [PreserveSig] int FinishOperations(int result);
    [PreserveSig] int PreRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name);
    [PreserveSig] int PostRenameItem(uint flags, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] string name, int result, IShellItem? created);
    [PreserveSig] int PreMoveItem(uint flags, IShellItem item, IShellItem target, [MarshalAs(UnmanagedType.LPWStr)] string? name);
    [PreserveSig] int PostMoveItem(uint flags, IShellItem item, IShellItem target, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? created);
    [PreserveSig] int PreCopyItem(uint flags, IShellItem item, IShellItem target, [MarshalAs(UnmanagedType.LPWStr)] string? name);
    [PreserveSig] int PostCopyItem(uint flags, IShellItem item, IShellItem target, [MarshalAs(UnmanagedType.LPWStr)] string? name, int result, IShellItem? created);
    [PreserveSig] int PreDeleteItem(uint flags, IShellItem item);
    [PreserveSig] int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created);
    [PreserveSig] int PreNewItem(uint flags, IShellItem target, [MarshalAs(UnmanagedType.LPWStr)] string name);
    [PreserveSig] int PostNewItem(uint flags, IShellItem target, [MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.LPWStr)] string? template, uint attributes, int result, IShellItem? created);
    [PreserveSig] int UpdateProgress(uint total, uint done);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
internal sealed class ProgressSink(ShellRequest request) : IFileOperationProgressSink
{
    internal ShellChange? Change;
    private nint _identity;
    private int Pre(IShellItem item)
    {
        if (string.Equals(ShellInterop.Name(item), request.Source, StringComparison.OrdinalIgnoreCase) || request.Action == FileAction.NewFolder)
        { var identity = Marshal.GetIUnknownForObject(item); _identity = identity; Marshal.Release(identity); }
        return 0;
    }
    private int Post(IShellItem item, int result, IShellItem? created)
    {
        var identity = Marshal.GetIUnknownForObject(item); bool matches = identity == _identity; Marshal.Release(identity);
        if (matches && result >= 0 && created != null)
            Change = new(request.Action, request.Source, ShellInterop.Name(created), request.Action == FileAction.Recycle ? ShellInterop.Name(created, 0x80028000) : null, result);
        return 0;
    }
    public int StartOperations() => 0;
    public int FinishOperations(int result) => 0;
    public int PreRenameItem(uint flags, IShellItem item, string name) => Pre(item);
    public int PostRenameItem(uint flags, IShellItem item, string name, int result, IShellItem? created) => Post(item, result, created);
    public int PreMoveItem(uint flags, IShellItem item, IShellItem target, string? name) => Pre(item);
    public int PostMoveItem(uint flags, IShellItem item, IShellItem target, string? name, int result, IShellItem? created) => Post(item, result, created);
    public int PreCopyItem(uint flags, IShellItem item, IShellItem target, string? name) => Pre(item);
    public int PostCopyItem(uint flags, IShellItem item, IShellItem target, string? name, int result, IShellItem? created) => Post(item, result, created);
    public int PreDeleteItem(uint flags, IShellItem item) => request.Action == FileAction.Recycle && (flags & 0x80) == 0 ? unchecked((int)0x800704C7) : Pre(item);
    public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created) => Post(item, result, created);
    public int PreNewItem(uint flags, IShellItem target, string name) => Pre(target);
    public int PostNewItem(uint flags, IShellItem target, string name, string? template, uint attributes, int result, IShellItem? created) => Post(target, result, created);
    public int UpdateProgress(uint total, uint done) => 0;
    public int ResetTimer() => 0;
    public int PauseTimer() => 0;
    public int ResumeTimer() => 0;
}
