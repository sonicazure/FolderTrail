using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FolderTrail.Core;

namespace FolderTrail;

internal sealed class DesktopTip : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private readonly ScreenRect _physicalBounds;

    internal DesktopTip(string message, ScreenPoint point)
    {
        double scale = Native.ScaleForPoint(point);
        Width = 300; Height = 54;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true; Background = Brushes.Transparent;
        ShowActivated = false; ShowInTaskbar = false; Topmost = true; IsHitTestVisible = false;
        Content = new Border
        {
            Background = Palette.Header, BorderBrush = Palette.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Padding = new Thickness(12, 8, 12, 8),
            Child = new TextBlock { Text = message, FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"), FontSize = 12, Foreground = Palette.Foreground, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }
        };
        _physicalBounds = PointerTipPlacement.Place(point, new(Width * scale, Height * scale), Native.WorkArea(point), 18 * scale);
        Left = _physicalBounds.X / scale; Top = _physicalBounds.Y / scale;
        SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            Native.MakePassiveOverlay(hwnd);
            Native.SetWindowBoundsPhysical(hwnd, _physicalBounds);
        };
        _timer.Tick += (_, _) => Close(); Loaded += (_, _) => _timer.Start(); Closed += (_, _) => _timer.Stop();
    }
}
