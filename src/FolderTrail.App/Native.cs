using System;
using System.Collections.Generic;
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
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int Size;
        public RECT Monitor, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct MouseData { public POINT Point; public uint MouseDataValue, Flags, Time; public nint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)] internal struct KeyboardData { public uint Key, Scan, Flags, Time; public nint ExtraInfo; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInputData
    {
        public int Dx, Dy;
        public uint MouseData, Flags, Time;
        public nint ExtraInfo;
    }
    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MouseInputData Mouse;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct InputRecord
    {
        public uint Type;
        public InputUnion Data;
    }
    internal static readonly nint SyntheticExtraInfo = new(0x4654524C);
    internal delegate nint HookCallback(int code, nint message, nint data);

    [DllImport("user32.dll")] internal static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, InputRecord[] inputs, int size);
    [DllImport("user32.dll")] internal static extern nint WindowFromPoint(POINT point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint window, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern nint MonitorFromPoint(POINT point, uint flags);
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MONITORINFO info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MONITORINFOEX info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DEVMODE devMode);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(nint window);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(nint monitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window, out RECT rect);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll", SetLastError = true)] internal static extern nint SetWindowsHookEx(int kind, HookCallback callback, nint module, uint thread);
    [DllImport("user32.dll")] internal static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] internal static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern nint GetModuleHandle(string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(nint handle);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
    [DllImport("imm32.dll")] private static extern nint ImmGetContext(nint window);
    [DllImport("imm32.dll")] private static extern bool ImmReleaseContext(nint window, nint context);
    [DllImport("imm32.dll", CharSet = CharSet.Unicode)] private static extern int ImmGetCompositionString(nint context, uint index, nint buffer, uint length);

    internal static double Scale => Math.Max(1, GetDpiForSystem() / 96d);
    internal static double ScaleForMonitor(nint monitor)
    {
        if (monitor != 0)
        {
            try
            {
                if (GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0 && dpiX >= 96)
                    return dpiX / 96d;
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        }
        return Scale;
    }
    internal static double ScaleForPoint(ScreenPoint point)
        => ScaleForMonitor(MonitorFromPoint(new() { X = (int)Math.Round(point.X), Y = (int)Math.Round(point.Y) }, 2));
    internal static double ScaleForWindow(nint window)
    {
        if (window != 0)
        {
            try
            {
                uint dpi = GetDpiForWindow(window);
                if (dpi >= 96) return dpi / 96d;
            }
            catch (EntryPointNotFoundException) { }
            return ScaleForMonitor(MonitorFromWindow(window, 2));
        }
        return Scale;
    }
    internal static bool TryGetWindowBoundsPhysical(nint window, out ScreenRect bounds)
    {
        bounds = default;
        if (window == 0 || !GetWindowRect(window, out var rect)) return false;
        bounds = new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        return true;
    }
    internal static void SetWindowBoundsPhysical(nint window, ScreenRect bounds)
    {
        if (window == 0) return;
        int x = (int)Math.Round(bounds.X), y = (int)Math.Round(bounds.Y);
        int width = Math.Max(1, (int)Math.Round(bounds.Width)), height = Math.Max(1, (int)Math.Round(bounds.Height));
        const uint flags = 0x0004 | 0x0010; // SWP_NOZORDER | SWP_NOACTIVATE
        SetWindowPos(window, 0, x, y, width, height, flags);
        if (TryGetWindowBoundsPhysical(window, out var actual) &&
            (Math.Abs(actual.X - x) > 1 || Math.Abs(actual.Y - y) > 1 || Math.Abs(actual.Width - width) > 1 || Math.Abs(actual.Height - height) > 1))
        {
            // Moving across mixed-DPI monitors may trigger WM_DPICHANGED adjustment; re-apply exact physical target.
            SetWindowPos(window, 0, x, y, width, height, flags);
        }
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindowEx(nint parent, nint after, string? className, string? windowName);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    internal static void MakePassiveOverlay(nint window) => SetWindowLongPtr(window, -20, GetWindowLongPtr(window, -20) | 0x080000A0);
    internal static void MakeNoActivate(nint window) => SetWindowLongPtr(window, -20, GetWindowLongPtr(window, -20) | 0x08000000);
    internal static void EnableClipChildren(nint window)
    {
        if (window == 0) return;
        const int gwlStyle = -16;
        const long wsClipChildren = 0x02000000L;
        SetWindowLongPtr(window, gwlStyle, new nint(GetWindowLongPtr(window, gwlStyle).ToInt64() | wsClipChildren));
    }
    internal static int MonitorRefreshRate(ScreenPoint point)
    {
        try
        {
            nint monitor = MonitorFromPoint(new() { X = (int)Math.Round(point.X), Y = (int)Math.Round(point.Y) }, 2);
            var info = new MONITORINFOEX { Size = Marshal.SizeOf<MONITORINFOEX>() };
            if (monitor != 0 && GetMonitorInfo(monitor, ref info) && !string.IsNullOrEmpty(info.DeviceName))
            {
                var mode = new DEVMODE { dmSize = (ushort)Marshal.SizeOf<DEVMODE>() };
                if (EnumDisplaySettings(info.DeviceName, -1, ref mode) && mode.dmDisplayFrequency >= 60)
                    return Math.Clamp((int)mode.dmDisplayFrequency, 60, 144);
            }
        }
        catch { }
        return 60;
    }
    internal static bool IsPassiveOverlay(nint window) => (GetWindowLongPtr(window, -20) & 0x080000A0) == 0x080000A0;
    internal static void SendToBack(nint window) => SetWindowPos(window, 1, 0, 0, 0, 0, 0x0010 | 0x0001 | 0x0002);
    internal static void RaiseAboveNoActivate(nint window, bool topmostBand)
    {
        if (window == 0) return;
        // Keep child panels above parent panels within the same Z-order band without stealing focus or promoting to Topmost.
        nint insertAfter = topmostBand ? -1 : 0; // HWND_TOPMOST (-1) or HWND_TOP (0)
        SetWindowPos(window, insertAfter, 0, 0, 0, 0, 0x0010 | 0x0001 | 0x0002);
    }
    internal static bool IsWindowEffectivelyVisible(nint window) => window != 0 && IsWindowVisible(window) && !IsIconic(window);
    internal static bool PrimaryButtonDown => (GetAsyncKeyState(GetSystemMetrics(23) == 0 ? 1 : 2) & 0x8000) != 0;
    internal static bool SecondaryButtonDown => (GetAsyncKeyState(GetSystemMetrics(23) == 0 ? 2 : 1) & 0x8000) != 0;
    internal static bool MiddleButtonDown => (GetAsyncKeyState(0x04) & 0x8000) != 0;
    internal static bool ShiftDown => (GetAsyncKeyState(0x10) & 0x8000) != 0;
    internal static bool ControlDown => (GetAsyncKeyState(0x11) & 0x8000) != 0;
    internal static bool AltDown => (GetAsyncKeyState(0x12) & 0x8000) != 0;
    internal static bool WinDown => (GetAsyncKeyState(0x5B) & 0x8000) != 0 || (GetAsyncKeyState(0x5C) & 0x8000) != 0;
    internal static bool ModifiersDown => ShiftDown || ControlDown || AltDown || WinDown;
    internal static ScreenPoint Cursor() { GetCursorPos(out var p); return new(p.X, p.Y); }
    private static string Class(nint window) { if (window == 0) return ""; var name = new StringBuilder(256); GetClassName(window, name, 256); return name.ToString(); }

    internal static bool IsOwnWindow(nint window)
    {
        if (window == 0) return false;
        uint self = (uint)Environment.ProcessId;
        GetWindowThreadProcessId(window, out uint pid);
        if (pid == self) return true;
        // Also check top-level root/owner so out-of-proc IPreviewHandler (prevhost.exe) child windows inside QuickPreviewWindow count as ours.
        nint root = GetAncestor(window, 2); // GA_ROOT
        if (root != 0 && root != window)
        {
            GetWindowThreadProcessId(root, out uint rootPid);
            if (rootPid == self) return true;
        }
        nint owner = GetAncestor(window, 3); // GA_ROOTOWNER
        if (owner != 0 && owner != window && owner != root)
        {
            GetWindowThreadProcessId(owner, out uint ownerPid);
            if (ownerPid == self) return true;
        }
        return false;
    }

    internal static nint ForegroundWindow => GetForegroundWindow();

    internal static string DescribeWindowAt(ScreenPoint point)
    {
        var window = WindowFromPoint(new() { X = (int)point.X, Y = (int)point.Y });
        if (window == 0) return "<none>";
        string cls = Class(window);
        nint root = GetAncestor(window, 2);
        string rootCls = root == 0 ? "" : Class(root);
        GetWindowThreadProcessId(window, out uint pid);
        return $"{cls}(root={rootCls},pid={pid},ours={pid == Environment.ProcessId})";
    }

    internal static nint DesktopListViewAt(ScreenPoint point) => DesktopListViewAt(point, out _, out _);

    internal static nint DesktopListViewAt(ScreenPoint point, out string hitClass, out string rootClass)
    {
        nint window = WindowFromPoint(new() { X = (int)point.X, Y = (int)point.Y });
        hitClass = Class(window);
        // Only a shell list or its view can own desktop gestures. Reject other controls
        // immediately, without looking up their foreground window, bounds or owner.
        if (hitClass is not ("SysListView32" or "SHELLDLL_DefView"))
        {
            rootClass = "";
            return 0;
        }
        rootClass = Class(GetAncestor(window, 2));
        if (!IsDesktopListHit(hitClass, rootClass)) return 0;
        return hitClass == "SysListView32" ? window : FindWindowEx(window, 0, "SysListView32", null);
    }

    internal static bool IsDesktopListHit(string hitClass, string rootClass)
        => hitClass is ("SysListView32" or "SHELLDLL_DefView") && rootClass is ("Progman" or "WorkerW");

    internal static bool IsForegroundElevated()
    {
        nint fg = GetForegroundWindow();
        if (fg == 0) return false;
        GetWindowThreadProcessId(fg, out uint pid);
        if (pid == 0 || pid == (uint)Environment.ProcessId) return false;
        const uint processQueryLimitedInfo = 0x1000;
        nint handle = OpenProcess(processQueryLimitedInfo, false, pid);
        if (handle != 0)
        {
            CloseHandle(handle);
            return false;
        }
        // ERROR_ACCESS_DENIED (5) indicates a higher-integrity / protected process where UIPI blocks non-elevated WH_MOUSE_LL.
        return Marshal.GetLastWin32Error() == 5;
    }

    internal static string DescribeForegroundWindow()
    {
        nint fg = GetForegroundWindow();
        if (fg == 0) return "<none>";
        GetWindowThreadProcessId(fg, out uint pid);
        return $"{Class(fg)}(pid={pid},elevated={IsForegroundElevated()})";
    }

    internal static bool IsDesktop(ScreenPoint point) => DesktopListViewAt(point) != 0;
    internal static bool IsOurs(ScreenPoint point)
    {
        var window = WindowFromPoint(new() { X = (int)point.X, Y = (int)point.Y });
        return IsOwnWindow(window);
    }
    private static bool IsDesktopOrShellClass(string className)
        => className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "NotifyIconOverflowWindow" or "TopLevelWindowForOverflowXamlIsland";

    internal static bool CanHandleEscape()
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0) return true;
        if (IsOwnWindow(foreground)) return true;
        string name = Class(foreground);
        if (IsDesktopOrShellClass(name)) return true;
        nint root = GetAncestor(foreground, 2);
        return root != 0 && IsDesktopOrShellClass(Class(root));
    }
    internal static bool IsSafeToAutoActivate()
    {
        if (PrimaryButtonDown || SecondaryButtonDown) return false;
        return CanHandleEscape();
    }
    internal static bool IsForegroundExternalApp()
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0) return false;
        if (IsOwnWindow(foreground)) return false;
        string name = Class(foreground);
        if (string.IsNullOrEmpty(name) || IsDesktopOrShellClass(name)) return false;
        nint root = GetAncestor(foreground, 2);
        if (root != 0 && IsDesktopOrShellClass(Class(root))) return false;
        return true;
    }
    internal static bool IsImeComposing()
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0) return false;
        nint himc = ImmGetContext(foreground);
        if (himc == 0) return false;
        try { return ImmGetCompositionString(himc, 0x0008, 0, 0) > 0; }
        finally { ImmReleaseContext(foreground, himc); }
    }
    internal static void SetRoundedCorners(nint handle)
    {
        if (handle == 0) return;
        int preference = 2; // DWMWCP_ROUND (Windows 11 native rounded corners + drop shadow)
        try { DwmSetWindowAttribute(handle, 33, ref preference, sizeof(int)); } catch { }
    }
    internal static ScreenRect WorkArea(ScreenPoint point)
    {
        var monitor = MonitorFromPoint(new() { X = (int)point.X, Y = (int)point.Y }, 2);
        var info = new MONITORINFO { Size = Marshal.SizeOf<MONITORINFO>() };
        GetMonitorInfo(monitor, ref info);
        return new(info.Work.Left, info.Work.Top, info.Work.Right - info.Work.Left, info.Work.Bottom - info.Work.Top);
    }
    private static InputRecord SecondaryButtonInput(bool down, bool swapped)
        => new() { Data = new() { Mouse = new() { Flags = (swapped ? 0x0002u : 0x0008u) << (down ? 0 : 1), ExtraInfo = SyntheticExtraInfo } } };

    internal static void SendSecondaryButton(bool down)
    {
        SendInput(1, [SecondaryButtonInput(down, GetSystemMetrics(23) != 0)], Marshal.SizeOf<InputRecord>());
    }

    internal static void SendSecondaryClick()
    {
        bool swapped = GetSystemMetrics(23) != 0;
        var down = SecondaryButtonInput(true, swapped);
        var up = SecondaryButtonInput(false, swapped);
        int size = Marshal.SizeOf<InputRecord>();
        if (SendInput(2, [down, up], size) == 1)
            SendInput(1, [up], size);
    }
    internal static void DarkTitle(nint handle, bool dark)
    {
        int enabled = dark ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
    }
}

internal sealed class InputHooks : IDisposable
{
    private const long StaleKeyMilliseconds = 4000;
    private bool _movePending;
    private ScreenPoint _latestMove;
    private readonly Native.HookCallback _mouseCallback, _keyboardCallback;
    private readonly Func<int, ScreenPoint, bool> _mouse;
    private readonly Func<uint, bool> _keyDown;
    private readonly Func<bool> _needsMoveDispatch;
    private readonly Dictionary<uint, long> _downKeys = [];
    private readonly HashSet<uint> _consumedKeys = [];
    private nint _mouseHook, _keyboardHook;
    private long _lastMouseEventTick = Environment.TickCount64;
    private ScreenPoint _lastHookPoint;
    private bool _awaitingMouseCallback;
    private bool _disposed;
    internal bool PhysicalRightDown { get; private set; }
    internal bool PhysicalMiddleDown { get; private set; }
    internal long LastMouseEventTick => _lastMouseEventTick;
    internal ScreenPoint LastHookPoint => _lastHookPoint;
    internal bool AwaitingMouseCallback => _awaitingMouseCallback;
    internal int ReinstallCount { get; private set; }

    internal InputHooks(Func<int, ScreenPoint, bool> mouse, Func<uint, bool> keyDown, Func<bool>? needsMoveDispatch = null)
    {
        _mouse = mouse; _keyDown = keyDown; _needsMoveDispatch = needsMoveDispatch ?? (() => true);
        _mouseCallback = MouseProc; _keyboardCallback = KeyboardProc;
        if (!InstallHooks()) { Dispose(); throw new InvalidOperationException(I18n.T("error.hooksFailed")); }
    }

    private bool InstallHooks()
    {
        var module = Native.GetModuleHandle(null);
        _mouseHook = Native.SetWindowsHookEx(14, _mouseCallback, module, 0);
        _keyboardHook = Native.SetWindowsHookEx(13, _keyboardCallback, module, 0);
        _lastHookPoint = Native.Cursor();
        _lastMouseEventTick = Environment.TickCount64;
        return _mouseHook != 0 && _keyboardHook != 0;
    }

    internal bool Reinstall(ScreenPoint cursor, bool includeKeyboard)
    {
        if (_disposed) return false;
        var module = Native.GetModuleHandle(null);
        nint mouse = Native.SetWindowsHookEx(14, _mouseCallback, module, 0);
        if (mouse == 0)
        {
            Paths.TraceInput($"Mouse hook registration failed: {Marshal.GetLastWin32Error()}");
            return false;
        }
        if (includeKeyboard)
        {
            nint keyboard = Native.SetWindowsHookEx(13, _keyboardCallback, module, 0);
            if (keyboard == 0)
            {
                int error = Marshal.GetLastWin32Error();
                Native.UnhookWindowsHookEx(mouse);
                Paths.TraceInput($"Keyboard hook registration failed: {error}");
                return false;
            }
            Native.UnhookWindowsHookEx(_keyboardHook);
            _keyboardHook = keyboard;
            ResetKeyStates();
        }
        if (_mouseHook != 0) { Native.UnhookWindowsHookEx(_mouseHook); _mouseHook = 0; }
        _mouseHook = mouse;
        PhysicalRightDown = false;
        PhysicalMiddleDown = false;
        TouchActivity(cursor);
        _awaitingMouseCallback = true;
        ReinstallCount++;
        return true;
    }

    internal void SyncPhysicalButtonStates(bool allowRightSync, bool allowMiddleSync)
    {
        // Recover from lost WM_*BUTTONUP events across UAC/admin UIPI boundaries when not actively swallowing a press.
        if (allowRightSync && PhysicalRightDown && !Native.SecondaryButtonDown)
            PhysicalRightDown = false;
        if (allowMiddleSync && PhysicalMiddleDown && !Native.MiddleButtonDown)
            PhysicalMiddleDown = false;
    }

    internal void TouchActivity(ScreenPoint point)
    {
        _lastMouseEventTick = Environment.TickCount64;
        _lastHookPoint = point;
    }

    internal void ForceClearPhysicalButtons()
    {
        PhysicalRightDown = false;
        PhysicalMiddleDown = false;
    }

    internal void ResetKeyStates()
    {
        _downKeys.Clear();
        _consumedKeys.Clear();
    }

    private nint MouseProc(int code, nint message, nint data)
    {
        if (code >= 0)
        {
            var item = Marshal.PtrToStructure<Native.MouseData>(data);
            if (item.ExtraInfo == Native.SyntheticExtraInfo)
                return Native.CallNextHookEx(_mouseHook, code, message, data);
            TouchActivity(new(item.Point.X, item.Point.Y));
            if (_awaitingMouseCallback && (item.Flags & 1) == 0)
            {
                _awaitingMouseCallback = false;
                Paths.TraceInput($"Mouse hook {ReinstallCount} received physical input.");
            }
            int msg = (int)message;
            if (msg == 0x0204) PhysicalRightDown = true;
            else if (msg == 0x0205) PhysicalRightDown = false;
            else if (msg == 0x0207) PhysicalMiddleDown = true;
            else if (msg == 0x0208) PhysicalMiddleDown = false;
            if (msg == 0x0200)
            {
                _latestMove = _lastHookPoint;
                if (!_movePending && _needsMoveDispatch())
                {
                    _movePending = true;
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Render, new Action(() => { _movePending = false; _mouse(0x0200, _latestMove); }));
                }
                return Native.CallNextHookEx(_mouseHook, code, message, data);
            }
            if (_mouse(msg, _lastHookPoint)) return 1;
        }
        return Native.CallNextHookEx(_mouseHook, code, message, data);
    }

    private nint KeyboardProc(int code, nint message, nint data)
    {
        if (code >= 0)
        {
            var item = Marshal.PtrToStructure<Native.KeyboardData>(data);
            uint key = item.Key;
            if (key is 0x1B or 0x08 or 0x20 or 0x25 or 0x26 or 0x27 or 0x28 or 0x50)
            {
                long now = Environment.TickCount64;
                if (message == 0x101 || message == 0x105)
                {
                    _downKeys.Remove(key);
                    if (_consumedKeys.Remove(key)) return 1;
                }
                else if (message == 0x100 || message == 0x104)
                {
                    // Auto-recover if a previous KEYUP was lost during UAC or foreground switch.
                    if (_downKeys.TryGetValue(key, out long downAt) && now - downAt > StaleKeyMilliseconds)
                    {
                        _downKeys.Remove(key);
                        _consumedKeys.Remove(key);
                    }
                    bool firstPress = !_downKeys.ContainsKey(key);
                    _downKeys[key] = now;
                    if (firstPress && _keyDown(key))
                    {
                        _consumedKeys.Add(key);
                        return 1;
                    }
                    if (!firstPress && _consumedKeys.Contains(key)) return 1;
                }
            }
        }
        return Native.CallNextHookEx(_keyboardHook, code, message, data);
    }

    public void Dispose()
    {
        _disposed = true;
        if (_mouseHook != 0) Native.UnhookWindowsHookEx(_mouseHook);
        if (_keyboardHook != 0) Native.UnhookWindowsHookEx(_keyboardHook);
        _mouseHook = _keyboardHook = 0;
    }
}
