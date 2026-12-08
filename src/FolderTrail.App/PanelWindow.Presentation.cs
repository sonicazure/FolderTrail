using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FolderTrail.Core;
using ExpandDirection = FolderTrail.Core.ExpandDirection;

namespace FolderTrail;

internal sealed partial class PanelWindow
{
    private void ShowDirectoryContent(bool animate)
    {
        _count.Visibility = Visibility.Visible;
        _contentHost.Opacity = 1;
        _contentHost.IsHitTestVisible = true;
        if (!animate || !IsVisible || !AnimationsEnabled) return;
        var (axis, offset) = OpeningSlide(ActualDirection);
        _contentHost.BeginAnimation(OpacityProperty, EntranceAnimation(0, 1, ContentFadeMilliseconds));
        var slide = EntranceAnimation(offset, 0, ContentFadeMilliseconds);
        slide.Completed += (_, _) => _contentSlide.BeginAnimation(axis, null);
        _contentSlide.BeginAnimation(axis, slide);
    }

    internal void Place(ScreenRect rect, ExpandDirection? direction = null)
    {
        if (direction != null) ActualDirection = direction.Value;
        _physicalBounds = rect;
        double scale = Native.ScaleForPoint(rect.Center);
        UpdateFolioGeometry(rect.Width / scale - 2 * ShadowMargin, rect.Height / scale - 2 * ShadowMargin);
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0) Native.SetWindowBoundsPhysical(hwnd, rect);
        else { Width = rect.Width / scale; Height = rect.Height / scale; Left = rect.X / scale; Top = rect.Y / scale; }
    }
    internal void Reveal()
    {
        int version = ++_animationVersion;
        StopOpeningSlide();
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;

        bool animate = AnimationsEnabled;
        if (animate)
        {
            _revealing = true;
            _revealSince = Environment.TickCount64;
            if (!_contentHost.IsHitTestVisible)
                _openingSlide = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var (axis, offset) = OpeningSlide(ActualDirection);
            var slide = EntranceAnimation(offset, 0, _preferences.AnimationMilliseconds);
            slide.Completed += (_, _) =>
            {
                if (version != _animationVersion) return;
                StopOpeningSlide();
                OnRevealSettled();
            };
            _slide.BeginAnimation(axis, slide);
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        if (_controller.Checking) Native.SendToBack(new WindowInteropHelper(this).Handle);
        ResumeRefresh();
        if (!animate) OnRevealSettled();
    }

    private bool AnimationsEnabled => _preferences.Animations && SystemParameters.ClientAreaAnimation;

    private static DoubleAnimation EntranceAnimation(double from, double to, int milliseconds)
        => new(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };

    private static (DependencyProperty Axis, double Offset) OpeningSlide(ExpandDirection direction) => direction switch
    {
        ExpandDirection.Left => (TranslateTransform.XProperty, 8),
        ExpandDirection.Up => (TranslateTransform.YProperty, 8),
        ExpandDirection.Down => (TranslateTransform.YProperty, -8),
        _ => (TranslateTransform.XProperty, -8)
    };

    private void StopOpeningSlide()
    {
        if (!_revealing) return;
        _revealing = false;
        _slide.BeginAnimation(TranslateTransform.XProperty, null);
        _slide.BeginAnimation(TranslateTransform.YProperty, null);
        _openingSlide?.TrySetResult();
        _openingSlide = null;
    }

    private void OnRevealSettled()
    {
        if (_closed || _retiring || !_contentHost.IsHitTestVisible) return;
        EnsureWatcherStarted();
        if (_deferredExactIconEntries is { } deferred)
        {
            var tcs = _deferredExactIconsTcs;
            _deferredExactIconEntries = null;
            _deferredExactIconsTcs = null;
            StartExactIconLoading(deferred, tcs);
        }
    }
    internal void HideForFile()
    {
        CancelInlineRename();
        ++_animationVersion;
        StopOpeningSlide();
        OnRevealSettled();
        Hide();
    }
    internal void ForceCloseImmediately()
    {
        if (_closed) return;
        _retiring = true;
        StopOpeningSlide();
        CancelInlineRename();
        ++_animationVersion;
        _initialPrefetch?.Cancel();
        _readCancellation?.Cancel();
        CancelIconLoading();
        _watcher?.Dispose();
        _refreshTimer.Stop();
        Close();
    }
    internal void Retire(bool immediate = false)
    {
        if (_closed || _retiring) return;
        _retiring = true; StopOpeningSlide(); CancelInlineRename(); ++_animationVersion; IsHitTestVisible = false; _initialPrefetch?.Cancel(); _readCancellation?.Cancel(); CancelIconLoading(); _watcher?.Dispose(); _refreshTimer.Stop();
        // Immediately make the retiring HWND click-through at the Win32 level so WindowFromPoint never hits a fading ghost panel.
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0) Native.MakePassiveOverlay(hwnd);
        if (immediate || !IsVisible || !AnimationsEnabled) { Close(); return; }
        var failsafe = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        failsafe.Tick += (_, _) => { failsafe.Stop(); if (!_closed) Close(); };
        failsafe.Start();
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(90));
        fade.Completed += (_, _) => { failsafe.Stop(); if (!_closed) Close(); };
        BeginAnimation(OpacityProperty, fade);
    }
}
