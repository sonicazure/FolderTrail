using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using FolderTrail.Core;

namespace FolderTrail;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)] internal struct POINT { public int X; public int Y; }
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
    [StructLayout(LayoutKind.Sequential)] internal struct MouseData { public POINT Point; public uint MouseDataValue, Flags, Time; public nint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] internal struct KeyboardData { public uint Key, Scan, Flags, Time; public nint ExtraInfo; }
    internal delegate nint HookCallback(int code, nint message, nint data);

    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] internal static extern nint WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(POINT point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] internal static extern nint SetWindowsHookEx(int kind, HookCallback callback, nint module, uint thread);
    [DllImport("user32.dll")] internal static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] internal static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint SendMessageTimeout(nint window, uint message, nint wParam, nint lParam, uint flags, uint timeout, out nint result);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(nint window, ref POINT point);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    internal static double Scale => Math.Max(1, GetDpiForSystem() / 96d);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    internal static void MakePassiveOverlay(nint window) => SetWindowLongPtr(window, -20, GetWindowLongPtr(window, -20) | 0x080000A0);
    internal static bool IsPassiveOverlay(nint window) => (GetWindowLongPtr(window, -20) & 0x080000A0) == 0x080000A0;
    internal static void SendToBack(nint window) => SetWindowPos(window, 1, 0, 0, 0, 0, 0x0010 | 0x0001 | 0x0002);
    internal static bool PrimaryButtonDown => (GetAsyncKeyState(GetSystemMetrics(23) == 0 ? 1 : 2) & 0x8000) != 0;
    internal static bool ModifiersDown => (GetAsyncKeyState(0x10) & 0x8000) != 0 || (GetAsyncKeyState(0x11) & 0x8000) != 0 || (GetAsyncKeyState(0x12) & 0x8000) != 0 || (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0;
    internal static ScreenPoint Cursor() { GetCursorPos(out var p); return new(p.X, p.Y); }
    private static string Class(nint window) { var name = new StringBuilder(256); GetClassName(window, name, 256); return name.ToString(); }
    internal static bool IsDesktop(ScreenPoint point)
    {
        var window = WindowFromPoint(new() { X = (int)point.X, Y = (int)point.Y });
        if (Class(window) != "SysListView32") return false;
        string rootClass = Class(GetAncestor(window, 2));
        return rootClass == "Progman" || rootClass == "WorkerW";
    }
    internal static bool IsOurs(ScreenPoint point)
    {
        var window = WindowFromPoint(new() { X = (int)point.X, Y = (int)point.Y });
        GetWindowThreadProcessId(window, out uint pid);
        return pid == Environment.ProcessId;
    }
    internal static bool CanHandleEscape()
    {
        var foreground = GetForegroundWindow();
        GetWindowThreadProcessId(foreground, out uint pid);
        string name = Class(foreground);
        return pid == Environment.ProcessId || name == "Progman" || name == "WorkerW";
    }
    internal static ScreenRect WorkArea(ScreenPoint point)
    {
        var monitor = MonitorFromPoint(new() { X = (int)point.X, Y = (int)point.Y }, 2);
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(monitor, ref info);
        return new(info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top);
    }
    internal static bool EndDesktopPress(ScreenPoint down)
    {
        var p = new POINT { X = (int)down.X, Y = (int)down.Y };
        var window = WindowFromPoint(p);
        if (Class(window) != "SysListView32") return false;
        ScreenToClient(window, ref p);
        // Bound cross-process waits so an unresponsive Explorer cannot freeze our input listener.
        if (SendMessageTimeout(window, 0x001F, 0, 0, 0x0002 | 0x0020, 80, out _) == 0) return false;
        return SendMessageTimeout(window, 0x0202, 0, (nint)((p.Y << 16) | (p.X & 0xffff)), 0x0002 | 0x0020, 80, out _) != 0;
    }
    internal static void DarkTitle(nint handle, bool dark)
    {
        int enabled = dark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
    }
}

internal sealed class InputHooks : IDisposable
{
    private bool _movePending;
    private ScreenPoint _latestMove;
    private readonly Native.HookCallback _mouseCallback, _keyboardCallback;
    private readonly Func<int, ScreenPoint, bool> _mouse;
    private readonly Func<bool> _escape;
    private nint _mouseHook, _keyboardHook;
    private bool _escapeDown, _escapeConsumed;
    internal InputHooks(Func<int, ScreenPoint, bool> mouse, Func<bool> escape)
    {
        _mouse = mouse; _escape = escape;
        _mouseCallback = MouseProc; _keyboardCallback = KeyboardProc;
        var module = Native.GetModuleHandle(null);
        _mouseHook = Native.SetWindowsHookEx(14, _mouseCallback, module, 0);
        _keyboardHook = Native.SetWindowsHookEx(13, _keyboardCallback, module, 0);
        if (_mouseHook == 0 || _keyboardHook == 0) { Dispose(); throw new InvalidOperationException("无法启用鼠标/键盘监听，请退出后重试。"); }
    }
    private nint MouseProc(int code, nint message, nint data)
    {
        if (code >= 0)
        {
            var item = Marshal.PtrToStructure<Native.MouseData>(data);
            if ((int)message == 0x0200)
            {
                _latestMove = new(item.Point.X, item.Point.Y);
                if (!_movePending)
                {
                    _movePending = true;
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, new Action(() => { _movePending = false; _mouse(0x0200, _latestMove); }));
                }
                return Native.CallNextHookEx(_mouseHook, code, message, data);
            }
            if (_mouse((int)message, new(item.Point.X, item.Point.Y))) return 1;
        }
        return Native.CallNextHookEx(_mouseHook, code, message, data);
    }
    private nint KeyboardProc(int code, nint message, nint data)
    {
        if (code >= 0)
        {
            var item = Marshal.PtrToStructure<Native.KeyboardData>(data);
            if (item.Key == 0x1B)
            {
                if (message == 0x101 || message == 0x105)
                {
                    bool consumed = _escapeConsumed; _escapeDown = false; _escapeConsumed = false;
                    if (consumed) return 1;
                }
                else if (message == 0x100 || message == 0x104)
                {
                    bool repeated = _escapeDown; _escapeDown = true;
                    if (!repeated) _escapeConsumed = Native.CanHandleEscape() && _escape();
                    if (_escapeConsumed) return 1;
                }
            }
        }
        return Native.CallNextHookEx(_keyboardHook, code, message, data);
    }
    public void Dispose()
    {
        if (_mouseHook != 0) Native.UnhookWindowsHookEx(_mouseHook);
        if (_keyboardHook != 0) Native.UnhookWindowsHookEx(_keyboardHook);
        _mouseHook = _keyboardHook = 0;
    }
}
