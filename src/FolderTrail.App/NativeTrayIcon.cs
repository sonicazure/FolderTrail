using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace FolderTrail;

/// <summary>
/// Lightweight Win32 Shell_NotifyIcon tray host replacing System.Windows.Forms.NotifyIcon,
/// eliminating ~24 MB of WinForms / System.Drawing runtime assemblies from self-contained builds.
/// </summary>
internal sealed class NativeTrayIcon : IDisposable
{
    private const int WmApp = 0x8000;
    private const int CallbackMessage = WmApp + 0x46;
    private const int WmLButtonUp = 0x0202;
    private const int WmRButtonUp = 0x0205;
    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;
    private const uint IconId = 1;

    private readonly HwndSource _messageWindow;
    private readonly uint _taskbarCreatedMessage;
    private readonly nint _hIcon;
    private readonly bool _ownsIcon;
    private string _text;
    private bool _visible;
    private bool _added;
    private bool _disposed;

    internal event Action? LeftClick;
    internal event Action? RightClick;

    internal NativeTrayIcon(string text, bool visible)
    {
        _text = TruncateTip(text);
        _visible = visible;
        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        (_hIcon, _ownsIcon) = LoadAppIcon();

        var parameters = new HwndSourceParameters("FolderTrailTrayHost")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0
        };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);

        if (_visible) AddOrUpdateIcon();
    }

    internal string Text
    {
        get => _text;
        set
        {
            string truncated = TruncateTip(value);
            if (_text == truncated) return;
            _text = truncated;
            if (!_disposed && _visible) AddOrUpdateIcon();
        }
    }

    internal bool Visible
    {
        get => _visible;
        set
        {
            if (_disposed || _visible == value) return;
            _visible = value;
            if (_visible) AddOrUpdateIcon();
            else RemoveIcon();
        }
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg == WmLButtonUp)
            {
                LeftClick?.Invoke();
                handled = true;
            }
            else if (mouseMsg == WmRButtonUp)
            {
                RightClick?.Invoke();
                handled = true;
            }
            return 0;
        }
        if (_taskbarCreatedMessage != 0 && (uint)msg == _taskbarCreatedMessage && _visible && !_disposed)
        {
            _added = false;
            AddOrUpdateIcon();
        }
        return 0;
    }

    private void AddOrUpdateIcon()
    {
        if (_messageWindow.Handle == 0) return;
        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _messageWindow.Handle,
            uID = IconId,
            uFlags = NifMessage | NifIcon | NifTip,
            uCallbackMessage = CallbackMessage,
            hIcon = _hIcon,
            szTip = _text
        };
        if (_added)
        {
            if (!Shell_NotifyIcon(NimModify, ref data))
            {
                _added = Shell_NotifyIcon(NimAdd, ref data);
            }
        }
        else
        {
            _added = Shell_NotifyIcon(NimAdd, ref data);
        }
    }

    private void RemoveIcon()
    {
        if (!_added || _messageWindow.Handle == 0) return;
        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _messageWindow.Handle,
            uID = IconId
        };
        Shell_NotifyIcon(NimDelete, ref data);
        _added = false;
    }

    private static (nint Handle, bool Owns) LoadAppIcon()
    {
        if (Environment.ProcessPath is { Length: > 0 } exe)
        {
            nint[] small = new nint[1];
            nint[] large = new nint[1];
            uint count = ExtractIconEx(exe, 0, large, small, 1);
            if (count > 0)
            {
                if (small[0] != 0)
                {
                    if (large[0] != 0) DestroyIcon(large[0]);
                    return (small[0], true);
                }
                if (large[0] != 0) return (large[0], true);
            }
        }
        return (LoadIcon(0, new nint(32512)), false); // IDI_APPLICATION fallback
    }

    private static string TruncateTip(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return value.Length <= 127 ? value : value[..127];
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        RemoveIcon();
        _messageWindow.RemoveHook(WndProc);
        _messageWindow.Dispose();
        if (_ownsIcon && _hIcon != 0) DestroyIcon(_hIcon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, nint[]? largeIcons, nint[]? smallIcons, uint count);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll")]
    private static extern nint LoadIcon(nint instance, nint iconName);
}
