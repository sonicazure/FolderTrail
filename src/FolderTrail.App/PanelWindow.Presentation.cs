using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using FolderTrail.Core;
using ExpandDirection = FolderTrail.Core.ExpandDirection;

namespace FolderTrail;

internal sealed partial class PanelWindow
{
    private void ShowDirectoryContent(bool animate)
    {
        _count.Visibility = Visibility.Visible;
        _contentHost.IsHitTestVisible = true;
        MotionEngine.Cancel(this, "contentSlide");
        _contentSliding = false;
        _contentSlide.X = 0;
        _contentSlide.Y = 0;

        if (!animate || !IsVisible || !AnimationsEnabled)
        {
            _contentHost.Opacity = 1;
            return;
        }

        var (horizontal, offset) = ContentSlideVector(ActualDirection);
        _contentSliding = true;
        MotionEngine.RunTimed(
            this,
            "contentSlide",
            ContentFadeMilliseconds,
            raw =>
            {
                double eased = MotionEngine.EaseOutQuint(raw);
                double pos = offset * (1.0 - eased);
                if (horizontal) { _contentSlide.X = pos; _contentSlide.Y = 0; }
                else { _contentSlide.X = 0; _contentSlide.Y = pos; }
                _contentHost.Opacity = Math.Min(1.0, MotionEngine.EaseOutCubic(Math.Min(1.0, raw * 1.45)));
            },
            () =>
            {
                _contentSliding = false;
                _contentSlide.X = 0;
                _contentSlide.Y = 0;
                _contentHost.Opacity = 1;
            });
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
        MotionEngine.Cancel(this, "retire");
        Opacity = 1;
        _card.Opacity = 1;
        _shadowLayer.Opacity = _elevated ? 1.0 : 0.56;
        _panelScale.ScaleX = 1;
        _panelScale.ScaleY = 1;
        _slide.X = 0;
        _slide.Y = 0;

        bool animate = AnimationsEnabled;
        bool horizontal = true;
        double offset = 0;
        double targetShadowOpacity = _elevated ? 1.0 : 0.56;
        if (animate)
        {
            _revealing = true;
            _revealSince = Environment.TickCount64;
            if (!_contentHost.IsHitTestVisible)
                _openingSlide = new(TaskCreationOptions.RunContinuationsAsynchronously);

            (horizontal, offset) = OpeningSlideVector(ActualDirection);
            // Apply initial t=0 pose BEFORE Show() so the very first presented frame never flashes at the destination,
            // then start the MotionEngine clock AFTER Show() so HWND creation never eats the opening frames.
            if (horizontal) { _slide.X = offset; _slide.Y = 0; }
            else { _slide.X = 0; _slide.Y = offset; }
            _panelScale.ScaleX = 0.974;
            _panelScale.ScaleY = 0.974;
            _card.Opacity = 0.12;
            _shadowLayer.Opacity = targetShadowOpacity * 0.12;
            EnableMotionCache();
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (Content == null) Content = _visualRoot;
        Show();
        if (_controller.Checking) Native.SendToBack(new WindowInteropHelper(this).Handle);
        if (animate && !_closed && !_retiring && version == _animationVersion)
        {
            MotionEngine.RunTimed(
                this,
                "open",
                _preferences.AnimationMilliseconds,
                raw =>
                {
                    if (version != _animationVersion) return;
                    double eased = MotionEngine.EaseOutQuint(raw);
                    double pos = offset * (1.0 - eased);
                    double scale = 0.974 + 0.026 * eased;
                    // Fast initial opacity bloom (0.12 -> 1.0 within first 48% of motion) while Window.Opacity remains 1.0.
                    double fade = 0.12 + 0.88 * MotionEngine.EaseOutCubic(Math.Min(1.0, raw / 0.48));
                    if (horizontal) { _slide.X = pos; _slide.Y = 0; }
                    else { _slide.X = 0; _slide.Y = pos; }
                    _panelScale.ScaleX = scale;
                    _panelScale.ScaleY = scale;
                    _card.Opacity = fade;
                    _shadowLayer.Opacity = targetShadowOpacity * fade;
                },
                () =>
                {
                    if (version != _animationVersion) return;
                    StopOpeningSlide();
                    OnRevealSettled();
                });
        }
        ResumeRefresh();
        if (!animate) OnRevealSettled();
    }

    private bool AnimationsEnabled => _preferences.Animations && SystemParameters.ClientAreaAnimation;

    private static (bool Horizontal, double Offset) OpeningSlideVector(ExpandDirection direction) => direction switch
    {
        ExpandDirection.Left => (true, 16),
        ExpandDirection.Up => (false, 16),
        ExpandDirection.Down => (false, -16),
        _ => (true, -16)
    };

    private static (bool Horizontal, double Offset) ContentSlideVector(ExpandDirection direction) => direction switch
    {
        ExpandDirection.Left => (true, 10),
        ExpandDirection.Up => (false, 10),
        ExpandDirection.Down => (false, -10),
        _ => (true, -10)
    };

    private void EnableMotionCache()
    {
        if (_card.CacheMode != null) return;
        nint hwnd = new WindowInteropHelper(this).Handle;
        double scale = hwnd != 0 ? Native.ScaleForWindow(hwnd) : Native.Scale;
        // Sub-pixel BitmapCache eliminates 1px integer snapping during high-refresh slides while keeping ClearType crisp.
        _card.CacheMode = new BitmapCache
        {
            RenderAtScale = scale,
            EnableClearType = true,
            SnapsToDevicePixels = false
        };
    }

    private void DisableMotionCache()
    {
        if (_card.CacheMode != null) _card.CacheMode = null;
    }

    private void StopOpeningSlide()
    {
        MotionEngine.Cancel(this, "open");
        _slide.X = 0;
        _slide.Y = 0;
        _panelScale.ScaleX = 1;
        _panelScale.ScaleY = 1;
        _card.Opacity = 1;
        _shadowLayer.Opacity = _elevated ? 1.0 : 0.56;
        DisableMotionCache();
        if (!_revealing) return;
        _revealing = false;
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
        MotionEngine.CancelAll(this);
        _contentSliding = false;
        _wheelAnimating = false;
        StopOpeningSlide();
        OnRevealSettled();
        Hide();
    }

    internal void ForceCloseImmediately()
    {
        if (_closed) return;
        _retiring = true;
        MotionEngine.CancelAll(this);
        _contentSliding = false;
        _wheelAnimating = false;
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
        bool reusable = !immediate && CanReturnRoot();
        _retiring = true;
        MotionEngine.CancelAll(this);
        _contentSliding = false;
        _wheelAnimating = false;
        StopOpeningSlide();
        CancelInlineRename();
        ++_animationVersion;
        IsHitTestVisible = false;
        _initialPrefetch?.Cancel();
        _readCancellation?.Cancel();
        CancelIconLoading();
        _watcher?.Dispose();
        _refreshTimer.Stop();

        // Immediately make the retiring HWND click-through at the Win32 level so WindowFromPoint never hits a fading ghost panel.
        nint hwnd = new WindowInteropHelper(this).Handle;
        nint previousBits = reusable ? Native.OverlayBits(hwnd) : 0;
        if (hwnd != 0) Native.MakePassiveOverlay(hwnd);
        if (immediate || !IsVisible || !AnimationsEnabled) { Close(); return; }

        var failsafe = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        int version = _animationVersion;
        void Finish()
        {
            failsafe.Stop();
            if (_closed || !_retiring || _animationVersion != version) return;
            if (!reusable || !_controller.TryRetainRoot(this, previousBits)) Close();
        }
        failsafe.Tick += (_, _) => Finish();
        failsafe.Start();

        var (horizontal, baseOffset) = OpeningSlideVector(ActualDirection);
        double exitOffset = baseOffset * 0.38;
        double startCardOpacity = _card.Opacity;
        double startShadowOpacity = _shadowLayer.Opacity;
        EnableMotionCache();

        MotionEngine.RunTimed(
            this,
            "retire",
            105,
            raw =>
            {
                if (_closed) return;
                double eased = MotionEngine.EaseOutCubic(raw);
                double pos = exitOffset * eased;
                double scale = 1.0 - 0.018 * eased;
                double alpha = 1.0 - eased;
                if (horizontal) { _slide.X = pos; _slide.Y = 0; }
                else { _slide.X = 0; _slide.Y = pos; }
                _panelScale.ScaleX = scale;
                _panelScale.ScaleY = scale;
                _card.Opacity = startCardOpacity * alpha;
                _shadowLayer.Opacity = startShadowOpacity * alpha;
            },
            Finish);
    }
}
