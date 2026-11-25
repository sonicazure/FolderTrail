using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace FolderTrail;

internal static class ShellContextMenu
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)] private static extern void SHParseDisplayName(string name, nint context, out nint pidl, uint mask, out uint attributes);
    [DllImport("shell32.dll", PreserveSig = false)] private static extern void SHBindToParent(nint pidl, ref Guid iid, out IShellFolder parent, out nint child);
    [DllImport("user32.dll")] private static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint owner, nint reserved);
    internal static void Show(Window owner, IReadOnlyList<string> paths, Func<string, bool> route)
    {
        if (paths.Count == 0) return;
        nint hwnd = new WindowInteropHelper(owner).Handle, menu = 0;
        var allocations = new List<nint>(); IShellFolder? parent = null; object? contextObject = null;
        HwndSource? source = HwndSource.FromHwnd(hwnd); HwndSourceHook? hook = null;
        try
        {
            var children = new nint[paths.Count]; var folderId = new Guid("000214E6-0000-0000-C000-000000000046");
            for (int index = 0; index < paths.Count; index++)
            {
                if (index > 0 && !FileOperations.Same(Path.GetDirectoryName(paths[0]), Path.GetDirectoryName(paths[index]))) throw new IOException(I18n.T("error.systemMenuSameDirOnly"));
                SHParseDisplayName(paths[index], 0, out var absolute, 0, out _); allocations.Add(absolute);
                SHBindToParent(absolute, ref folderId, out var current, out children[index]);
                if (parent == null) parent = current; else Marshal.ReleaseComObject(current);
            }
            var contextId = new Guid("000214E4-0000-0000-C000-000000000046");
            Marshal.ThrowExceptionForHR(parent!.GetUIObjectOf(hwnd, (uint)children.Length, children, ref contextId, 0, out var pointer));
            try { contextObject = Marshal.GetObjectForIUnknown(pointer); } finally { Marshal.Release(pointer); }
            var context = (IContextMenu)contextObject;
            var context2 = contextObject as IContextMenu2; var context3 = contextObject as IContextMenu3;
            hook = (nint window, int message, nint wParam, nint lParam, ref bool handled) =>
            {
                if (message is 0x0117 or 0x002b or 0x002c or 0x0120)
                {
                    if (context3 != null && context3.HandleMenuMsg2((uint)message, wParam, lParam, out nint result) >= 0) { handled = true; return result; }
                    if (context2 != null && context2.HandleMenuMsg((uint)message, wParam, lParam) >= 0) handled = true;
                }
                return 0;
            };
            source?.AddHook(hook); menu = CreatePopupMenu();
            Marshal.ThrowExceptionForHR(context.QueryContextMenu(menu, 0, 1, 0x7fff, 0));
            var point = Native.Cursor(); uint chosen = TrackPopupMenuEx(menu, 0x0100 | 0x0002, (int)point.X, (int)point.Y, hwnd, 0);
            if (chosen == 0) return;
            nint buffer = Marshal.AllocCoTaskMem(512 * 2); string verb = "";
            try { if (context.GetCommandString((nuint)(chosen - 1), 4, 0, buffer, 512) >= 0) verb = Marshal.PtrToStringUni(buffer) ?? ""; }
            finally { Marshal.FreeCoTaskMem(buffer); }
            if (route(verb.ToLowerInvariant())) return;
            var invoke = new InvokeInfo { Size = Marshal.SizeOf<InvokeInfo>(), Mask = 0x00004000 | 0x20000000, Owner = hwnd, Verb = (nint)(chosen - 1), VerbW = (nint)(chosen - 1), Show = 1, Point = new() { X = (int)point.X, Y = (int)point.Y } };
            Marshal.ThrowExceptionForHR(context.InvokeCommand(ref invoke));
        }
        finally
        {
            if (source != null && hook != null) source.RemoveHook(hook);
            if (menu != 0) DestroyMenu(menu);
            if (contextObject != null) Marshal.ReleaseComObject(contextObject);
            if (parent != null) Marshal.ReleaseComObject(parent);
            foreach (nint allocation in allocations) Marshal.FreeCoTaskMem(allocation);
        }
    }
    [StructLayout(LayoutKind.Sequential)] internal struct InvokeInfo
    {
        internal int Size; internal uint Mask; internal nint Owner, Verb, Parameters, Directory;
        internal int Show; internal uint HotKey; internal nint Icon, Title, VerbW, ParametersW, DirectoryW, TitleW; internal Native.POINT Point;
    }
}

[ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellFolder
{
    [PreserveSig] int ParseDisplayName(nint owner, nint context, nint name, nint eaten, out nint pidl, nint attributes);
    [PreserveSig] int EnumObjects(nint owner, uint flags, out nint enumerator);
    [PreserveSig] int BindToObject(nint pidl, nint context, ref Guid iid, out nint result);
    [PreserveSig] int BindToStorage(nint pidl, nint context, ref Guid iid, out nint result);
    [PreserveSig] int CompareIDs(nint hint, nint first, nint second);
    [PreserveSig] int CreateViewObject(nint owner, ref Guid iid, out nint result);
    [PreserveSig] int GetAttributesOf(uint count, nint items, ref uint attributes);
    [PreserveSig] int GetUIObjectOf(nint owner, uint count, [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] nint[] items, ref Guid iid, nint reserved, out nint result);
    [PreserveSig] int GetDisplayNameOf(nint pidl, uint flags, nint name);
    [PreserveSig] int SetNameOf(nint owner, nint pidl, nint name, uint flags, out nint result);
}
[ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IContextMenu
{
    [PreserveSig] int QueryContextMenu(nint menu, uint position, uint first, uint last, uint flags);
    [PreserveSig] int InvokeCommand(ref ShellContextMenu.InvokeInfo info);
    [PreserveSig] int GetCommandString(nuint command, uint flags, nint reserved, nint text, uint count);
}
[ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IContextMenu2
{
    [PreserveSig] int QueryContextMenu(nint menu, uint position, uint first, uint last, uint flags);
    [PreserveSig] int InvokeCommand(ref ShellContextMenu.InvokeInfo info);
    [PreserveSig] int GetCommandString(nuint command, uint flags, nint reserved, nint text, uint count);
    [PreserveSig] int HandleMenuMsg(uint message, nint wParam, nint lParam);
}
[ComImport, Guid("bcfce0a0-ec17-11d0-8d10-00a0c90f2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IContextMenu3
{
    [PreserveSig] int QueryContextMenu(nint menu, uint position, uint first, uint last, uint flags);
    [PreserveSig] int InvokeCommand(ref ShellContextMenu.InvokeInfo info);
    [PreserveSig] int GetCommandString(nuint command, uint flags, nint reserved, nint text, uint count);
    [PreserveSig] int HandleMenuMsg(uint message, nint wParam, nint lParam);
    [PreserveSig] int HandleMenuMsg2(uint message, nint wParam, nint lParam, out nint result);
}
