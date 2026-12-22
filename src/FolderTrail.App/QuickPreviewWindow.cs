using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using FolderTrail.Core;
using ExpandDirection = FolderTrail.Core.ExpandDirection;

namespace FolderTrail;

internal sealed class QuickPreviewWindow : Window
{
    private const double CardWidth = 420;
    private const double CardHeight = 500;
    private const int MaxTextBytes = 64 * 1024;
    private const long MaxImageBytes = 32L * 1024 * 1024;
    private const int WmEraseBkgnd = 0x0014;
    private const int WmSizing = 0x0214;
    private const int WmEnterSizeMove = 0x0231;
    private const int WmExitSizeMove = 0x0232;

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp", ".tif", ".tiff", ".ico"
    };

    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".xml", ".yaml", ".yml", ".csv", ".tsv", ".log",
        ".ini", ".cfg", ".conf", ".toml", ".cs", ".csproj", ".props", ".targets", ".sln",
        ".js", ".jsx", ".ts", ".tsx", ".py", ".java", ".go", ".rs", ".c", ".cpp", ".h", ".hpp",
        ".html", ".htm", ".css", ".scss", ".sql", ".ps1", ".psm1", ".bat", ".cmd", ".sh",
        ".gitignore", ".gitattributes", ".editorconfig", ".env"
    };

    private static readonly Guid ImageFactoryIid = new("bcc18b79-ba16-442f-80c4-8a59c30c463b");

    private readonly Action<QuickPreviewWindow, string> _openExternal;
    private readonly Func<QuickPreviewWindow, bool> _requestPin;
    private readonly Action<QuickPreviewWindow, PinMode> _pinChanged;
    private readonly Action<QuickPreviewWindow> _closeRequested;
    private readonly bool _allowNativeHost;
    private readonly bool _checkMode;
    private readonly Border _card;
    private readonly TextBlock _title;
    private readonly TextBlock _meta;
    private readonly Button _copyText;
    private readonly Button _pinButton;
    private readonly System.Windows.Shapes.Path _pinGlyph;
    private readonly Border _pinTopBar;
    private readonly Button _openButton;
    private readonly Grid _body;
    private PreviewHandlerHost? _activeHost;
    private HwndSource? _hwndSource;
    private ScreenRect? _physicalBounds;
    private CancellationTokenSource? _loadCts;
    private TaskCompletionSource _loadFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private string? _copyableText;
    private bool _closed;

    internal string? CurrentPath { get; private set; }
    internal string PreviewKind { get; private set; } = "";
    internal PinMode PinMode { get; private set; } = PinMode.None;
    internal bool IsPinned => PinMode != PinMode.None;
    internal Task LoadFinished => _loadFinished.Task;
    internal bool PinVisualPinned => BranchVisual.GetIsPinned(_pinButton);
    internal bool PinVisualTopmost => BranchVisual.GetIsTopmostPinned(_pinButton);

    internal ScreenRect ScreenBounds
    {
        get
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != 0 && Native.TryGetWindowBoundsPhysical(hwnd, out var actual)) return actual;
            return _physicalBounds ?? new(Left * Native.Scale, Top * Native.Scale, ActualWidth * Native.Scale, ActualHeight * Native.Scale);
        }
    }

    internal QuickPreviewWindow(
        bool topmost,
        bool allowNativeHost,
        bool checkMode,
        Action<QuickPreviewWindow, string> openExternal,
        Func<QuickPreviewWindow, bool> requestPin,
        Action<QuickPreviewWindow, PinMode> pinChanged,
        Action<QuickPreviewWindow> closeRequested)
    {
        _openExternal = openExternal;
        _requestPin = requestPin;
        _pinChanged = pinChanged;
        _closeRequested = closeRequested;
        _allowNativeHost = allowNativeHost;
        _checkMode = checkMode;

        Title = I18n.T("preview.title.quick");
        Width = CardWidth;
        Height = CardHeight;
        MinWidth = 300;
        MinHeight = 260;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = !checkMode && topmost;
        Background = Palette.Background;
        Foreground = Palette.Foreground;
        FontFamily = Typography.Ui;
        FontSize = 12;
        Typography.Apply(this);
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            UseAeroCaptionButtons = false
        });

        _card = new Border
        {
            BorderThickness = new Thickness(1),
            BorderBrush = Palette.ActiveBorder,
            Background = Palette.Background,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        var dock = new DockPanel();
        _card.Child = dock;
        Content = _card;

        var header = new Border
        {
            Height = 60,
            Background = Palette.Header,
            BorderBrush = Palette.Border,
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        header.MouseLeftButtonDown += OnHeaderMouseLeftButtonDown;
        var headerGrid = new Grid { Margin = new Thickness(13, 9, 8, 8) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition());
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.Children.Add(new Border { Background = Palette.Accent, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 1, 0, 1) });

        var titleStack = new StackPanel { Margin = new Thickness(10, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        _title = new TextBlock { FontSize = 13.5, FontWeight = Typography.HeadingWeight, TextTrimming = TextTrimming.CharacterEllipsis };
        _meta = new TextBlock { FontSize = 10.5, Foreground = Palette.Muted, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        titleStack.Children.Add(_title);
        titleStack.Children.Add(_meta);
        Grid.SetColumn(titleStack, 1);
        headerGrid.Children.Add(titleStack);

        var buttonStyle = PanelStyles.HeaderButton();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -1, 0, 0) };
        _copyText = new Button { Content = I18n.T("preview.copy"), Style = buttonStyle, Width = double.NaN, MinWidth = 44, Padding = new Thickness(8, 0, 8, 0), FontSize = 11, Visibility = Visibility.Collapsed };
        System.Windows.Automation.AutomationProperties.SetName(_copyText, I18n.T("preview.copyAccessible"));
        _copyText.Click += (_, _) =>
        {
            if (string.IsNullOrEmpty(_copyableText)) return;
            try
            {
                Clipboard.SetText(_copyableText);
                _copyText.Content = I18n.T("preview.copied");
            }
            catch (COMException) { }
        };

        _pinGlyph = new System.Windows.Shapes.Path
        {
            Width = 12, Height = 12, Stretch = Stretch.Uniform,
            Data = Geometry.Parse("M7.5,1.5 L10.5,4.5 L8.6,6.4 L9.2,9.2 L7.8,10.2 L5.8,8.2 L2.2,11.8 M5.8,8.2 L3.8,6.2 L4.8,4.8 L7.6,5.4 L7.5,1.5"),
            StrokeThickness = 1.35, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        _pinTopBar = new Border
        {
            Width = 11, Height = 1.6, CornerRadius = new CornerRadius(0.8),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -2.5, 0, 0), Visibility = Visibility.Collapsed
        };
        var pinVisual = new Grid { Width = 14, Height = 15, ClipToBounds = false };
        pinVisual.Children.Add(_pinTopBar);
        pinVisual.Children.Add(_pinGlyph);
        _pinButton = new Button { Content = pinVisual, Style = buttonStyle, Margin = new Thickness(2, 0, 0, 0) };
        _pinGlyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new Binding("Foreground") { Source = _pinButton });
        _pinTopBar.SetBinding(Border.BackgroundProperty, new Binding("Foreground") { Source = _pinButton });
        System.Windows.Automation.AutomationProperties.SetName(_pinButton, I18n.T("preview.pinAccessible"));
        _pinButton.Click += (_, _) => CyclePin();

        var openGlyph = new System.Windows.Shapes.Path
        {
            Width = 11, Height = 11, Stretch = Stretch.Uniform,
            Data = Geometry.Parse("M2,9 L9,2 M4,2 L9,2 L9,7"),
            StrokeThickness = 1.35, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
        };
        _openButton = new Button { Content = openGlyph, Style = buttonStyle, Margin = new Thickness(2, 0, 0, 0), ToolTip = I18n.T("preview.openDefault") };
        openGlyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new Binding("Foreground") { Source = _openButton });
        System.Windows.Automation.AutomationProperties.SetName(_openButton, I18n.T("preview.openDefault"));
        _openButton.Click += (_, _) =>
        {
            if (CurrentPath is { } path) _openExternal(this, path);
        };

        var closeGlyph = new System.Windows.Shapes.Path
        {
            Width = 10, Height = 10, Stretch = Stretch.Uniform,
            Data = Geometry.Parse("M1.5,1.5 L8.5,8.5 M8.5,1.5 L1.5,8.5"),
            StrokeThickness = 1.35, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        var closeButton = new Button { Content = closeGlyph, Style = buttonStyle, Margin = new Thickness(2, 0, 0, 0), ToolTip = I18n.T("preview.closeTip") };
        closeGlyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new Binding("Foreground") { Source = closeButton });
        System.Windows.Automation.AutomationProperties.SetName(closeButton, I18n.T("preview.closeAccessible"));
        closeButton.Click += (_, _) => _closeRequested(this);

        actions.Children.Add(_copyText);
        actions.Children.Add(_pinButton);
        actions.Children.Add(_openButton);
        actions.Children.Add(closeButton);
        Grid.SetColumn(actions, 2);
        headerGrid.Children.Add(actions);

        header.Child = headerGrid;
        DockPanel.SetDock(header, Dock.Top);
        dock.Children.Add(header);

        _body = new Grid { Margin = new Thickness(10) };
        dock.Children.Add(_body);

        UpdatePinVisual();

        PreviewKeyDown += (_, args) =>
        {
            if (Keyboard.Modifiers != ModifierKeys.None) return;
            if (args.Key == Key.Escape)
            {
                args.Handled = true;
                _closeRequested(this);
            }
            else if (args.Key == Key.Space && !IsPinned)
            {
                args.Handled = true;
                _closeRequested(this);
            }
        };
        SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            Native.EnableClipChildren(hwnd);
            Native.SetRoundedCorners(hwnd);
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProc);
            if (_physicalBounds is { } pending) Native.SetWindowBoundsPhysical(hwnd, pending);
        };
        Closed += (_, _) =>
        {
            _closed = true;
            MotionEngine.CancelAll(this);
            _hwndSource?.RemoveHook(WndProc);
            _hwndSource = null;
            CancelPendingLoad();
            DisposeActiveHost();
            _loadFinished.TrySetResult();
        };
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmEraseBkgnd)
        {
            handled = true;
            return new nint(1);
        }
        if (msg == WmEnterSizeMove)
            _activeHost?.BeginInteractiveSizeMove();
        else if (msg == WmSizing)
            _activeHost?.OnInteractiveSizing();
        else if (msg == WmExitSizeMove)
            _activeHost?.EndInteractiveSizeMove();
        return 0;
    }

    private void OnHeaderMouseLeftButtonDown(object sender, MouseButtonEventArgs args)
    {
        if (_closed || _checkMode || args.ButtonState != MouseButtonState.Pressed) return;
        if (IsInsideButton(args.OriginalSource as DependencyObject)) return;
        try { DragMove(); }
        catch (InvalidOperationException) { }
    }

    private static bool IsInsideButton(DependencyObject? source)
    {
        while (source != null)
        {
            if (source is Button) return true;
            source = VisualTreeHelper.GetParent(source);
        }
        return false;
    }

    internal bool CyclePin()
    {
        if (_closed) return false;
        if (PinMode == PinMode.None)
        {
            if (!_requestPin(this)) return false;
            ApplyPinMode(PinMode.Desktop);
            return true;
        }
        // Once detached as an independent window, clicking the pin only toggles Desktop <-> Topmost.
        // Closing is always handled explicitly by the X button (or Esc when focused).
        ApplyPinMode(PinMode == PinMode.Desktop ? PinMode.Topmost : PinMode.Desktop);
        return true;
    }

    private void ApplyPinMode(PinMode mode)
    {
        if (_closed || PinMode == mode) return;
        PinMode = mode;
        Topmost = !_checkMode && mode == PinMode.Topmost;
        UpdatePinVisual();
        _pinChanged(this, mode);
    }

    private void UpdatePinVisual()
    {
        bool pinned = PinMode != PinMode.None;
        bool topmost = PinMode == PinMode.Topmost;
        BranchVisual.SetIsPinned(_pinButton, pinned);
        BranchVisual.SetIsTopmostPinned(_pinButton, topmost);
        _pinGlyph.RenderTransform = pinned ? new RotateTransform(-45) : Transform.Identity;
        _pinTopBar.Visibility = topmost ? Visibility.Visible : Visibility.Collapsed;
        _card.BorderBrush = topmost ? Palette.Accent : Palette.ActiveBorder;
        _pinButton.ToolTip = PinMode switch
        {
            PinMode.Desktop => I18n.T("preview.pinTip.desktop"),
            PinMode.Topmost => I18n.T("preview.pinTip.topmost"),
            _ => I18n.T("preview.pinTip.unpinned")
        };
        Title = PinMode switch
        {
            PinMode.Desktop => I18n.T("preview.title.desktop"),
            PinMode.Topmost => I18n.T("preview.title.topmost"),
            _ => I18n.T("preview.title.quick")
        };
    }

    internal void SetTopmostMode(bool topmost)
    {
        if (_closed || IsPinned) return;
        bool desired = !_checkMode && topmost;
        if (Topmost != desired) Topmost = desired;
    }

    internal async Task ExportPreviewAsync(string name)
    {
        UpdateLayout();
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Render);
        double scale = Native.ScaleForWindow(new WindowInteropHelper(this).Handle);
        var surface = (FrameworkElement)Content;
        var output = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth * scale), (int)Math.Ceiling(surface.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        output.Render(surface);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(output));
        string directory = Path.Combine(Paths.ProjectRoot, "artifacts");
        Directory.CreateDirectory(directory);
        using var file = File.Create(Path.Combine(directory, name));
        encoder.Save(file);
    }

    internal void Place(ScreenRect sourceRow, ScreenRect parentPanel, ExpandDirection preferred)
    {
        var anchor = sourceRow.Center;
        double scale = Native.ScaleForPoint(anchor);
        var work = Native.WorkArea(anchor);
        var size = new ScreenSize(CardWidth * scale, CardHeight * scale);
        var placed = PanelPlacement.Place(sourceRow, parentPanel, size, work, preferred, false, 8 * scale, 0);
        _physicalBounds = placed.Bounds;
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0) Native.SetWindowBoundsPhysical(hwnd, placed.Bounds);
        else
        {
            Width = placed.Bounds.Width / scale;
            Height = placed.Bounds.Height / scale;
            Left = placed.Bounds.X / scale;
            Top = placed.Bounds.Y / scale;
        }
    }

    internal void ShowEntry(FileEntry entry, ScreenRect sourceRow, ScreenRect parentPanel, ExpandDirection preferred)
    {
        Place(sourceRow, parentPanel, preferred);
        if (!IsVisible)
        {
            Show();
            if (!_allowNativeHost) Native.SendToBack(new WindowInteropHelper(this).Handle);
            if (!_checkMode && SystemParameters.ClientAreaAnimation)
            {
                var scale = new ScaleTransform(0.972, 0.972);
                _card.RenderTransform = scale;
                MotionEngine.RunTimed(this, "previewOpen", 135, raw =>
                {
                    double eased = MotionEngine.EaseOutQuint(raw);
                    double s = 0.972 + 0.028 * eased;
                    scale.ScaleX = s;
                    scale.ScaleY = s;
                    _card.Opacity = 0.15 + 0.85 * MotionEngine.EaseOutCubic(Math.Min(1.0, raw * 1.6));
                }, () =>
                {
                    _card.RenderTransform = Transform.Identity;
                    _card.Opacity = 1;
                });
            }
        }

        if (FileOperations.Same(CurrentPath, entry.FullPath) && _loadFinished.Task.IsCompleted) return;
        CurrentPath = entry.FullPath;
        _title.Text = entry.Name;
        _meta.Text = I18n.T("preview.preparing");
        _copyableText = null;
        _copyText.Content = I18n.T("preview.copy");
        _copyText.Visibility = Visibility.Collapsed;
        _openButton.Visibility = entry.IsDirectory ? Visibility.Collapsed : Visibility.Visible;
        DisposeActiveHost();
        SetLoadingVisual();

        CancelPendingLoad();
        var cts = new CancellationTokenSource();
        _loadCts = cts;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _loadFinished = done;
        _ = LoadContentAsync(entry, cts, done);
    }

    private void CancelPendingLoad()
    {
        try { _loadCts?.Cancel(); } catch (ObjectDisposedException) { }
    }

    private void DisposeActiveHost()
    {
        var host = _activeHost;
        _activeHost = null;
        if (host == null) return;
        try
        {
            host.UnloadHandler();
            host.Dispose();
        }
        catch { }
    }

    private void SetLoadingVisual()
    {
        _body.Children.Clear();
        _body.Children.Add(new TextBlock
        {
            Text = I18n.T("preview.loading"),
            Foreground = Palette.Muted,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        });
    }

    private async Task LoadContentAsync(FileEntry entry, CancellationTokenSource cts, TaskCompletionSource done)
    {
        var token = cts.Token;
        try
        {
            string modified = entry.Modified == default ? "" : entry.Modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
            if (entry.IsCloudPlaceholder)
            {
                PreviewKind = "CloudPlaceholder";
                _meta.Text = I18n.F("preview.cloudMeta", FormatSize(entry.Length)) + (modified.Length > 0 ? $"  {modified}" : "");
                RenderSummaryCard(entry.Icon, I18n.T("preview.cloudTitle"), I18n.T("preview.cloudBody"));
                return;
            }

            if (entry.IsDirectory || entry.IsFolderShortcut)
            {
                string folderPath = entry.NavigablePath;
                int itemCount = await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        int count = 0;
                        foreach (string _ in Directory.EnumerateFileSystemEntries(folderPath, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, IgnoreInaccessible = true }))
                        {
                            token.ThrowIfCancellationRequested();
                            count++;
                            if (count >= 1000) break;
                        }
                        return count;
                    }
                    catch { return -1; }
                }, token);
                if (_closed || token.IsCancellationRequested) return;
                PreviewKind = "Folder";
                string countText = itemCount < 0 ? I18n.T("preview.folder") : itemCount >= 1000 ? I18n.T("preview.items1000Plus") : I18n.F("preview.itemsCount", itemCount);
                _meta.Text = entry.IsFolderShortcut ? I18n.F("preview.folderShortcutMeta", countText) : $"{countText}" + (modified.Length > 0 ? $"  {modified}" : "");
                string detail = entry.IsFolderShortcut ? I18n.F("preview.shortcutTarget", entry.ShortcutTarget ?? "") : folderPath;
                RenderSummaryCard(entry.Icon, entry.Name, detail);
                return;
            }

            string ext = Path.GetExtension(entry.FullPath);
            if (ImageExtensions.Contains(ext) && entry.Length <= MaxImageBytes)
            {
                var imgResult = await Task.Run(() => TryLoadImage(entry.FullPath, token), token);
                if (_closed || token.IsCancellationRequested) return;
                if (imgResult != null)
                {
                    PreviewKind = "Image";
                    _meta.Text = $"{imgResult.Value.PixelWidth} × {imgResult.Value.PixelHeight}  {FormatSize(entry.Length)}" + (modified.Length > 0 ? $"  {modified}" : "");
                    RenderImage(imgResult.Value.Image);
                    return;
                }
            }

            if (TextExtensions.Contains(ext) || (string.IsNullOrEmpty(ext) && entry.Length > 0 && entry.Length <= 256 * 1024))
            {
                var textResult = await Task.Run(() => TryLoadText(entry.FullPath, token), token);
                if (_closed || token.IsCancellationRequested) return;
                if (textResult != null)
                {
                    PreviewKind = "Text";
                    _copyableText = textResult.Value.Text;
                    _copyText.Visibility = Visibility.Visible;
                    _meta.Text = (textResult.Value.Truncated ? I18n.F("preview.textTruncated", FormatSize(entry.Length)) : I18n.F("preview.textMeta", FormatSize(entry.Length)))
                        + (modified.Length > 0 ? $"  {modified}" : "");
                    RenderText(textResult.Value.Text, monospace: true);
                    return;
                }
            }

            // Dual-track document preview (PDF / Word / PowerPoint / Excel / RTF):
            // Track 1: Native Windows COM IPreviewHandler (Edge PDF, Office, etc.) hosted via HwndHost.
            // Track 2: Zero-dependency OpenXML text/slide/sheet extractor fallback.
            if (PreviewHandlers.DocumentExtensions.Contains(ext))
            {
                if (_allowNativeHost && PreviewHandlers.ResolveHandlerClsid(ext) is { } clsid)
                {
                    if (_closed || token.IsCancellationRequested) return;
                    if (TryMountNativePreview(clsid, entry.FullPath))
                    {
                        PreviewKind = "NativeDocument";
                        string docLabel = I18n.F("preview.nativePreview", ext.TrimStart('.').ToUpperInvariant());
                        _meta.Text = $"{docLabel}  {FormatSize(entry.Length)}" + (modified.Length > 0 ? $"  {modified}" : "");
                        return;
                    }
                }

                if (PreviewHandlers.OpenXmlExtensions.Contains(ext))
                {
                    var extracted = await Task.Run(() => PreviewHandlers.TryExtractOpenXmlText(entry.FullPath, token), token);
                    if (_closed || token.IsCancellationRequested) return;
                    if (extracted != null)
                    {
                        PreviewKind = "OpenXmlDocument";
                        _copyableText = extracted.Text;
                        _copyText.Visibility = Visibility.Visible;
                        _meta.Text = (extracted.Truncated ? I18n.F("preview.excerpt", extracted.KindLabel) : extracted.KindLabel)
                            + $"  {FormatSize(entry.Length)}" + (modified.Length > 0 ? $"  {modified}" : "");
                        RenderText(extracted.Text, monospace: false);
                        return;
                    }
                }
            }

            // Fallback: Windows native shell thumbnail (covers Video, Fonts, unsupported docs) + metadata.
            ImageSource? thumb = null;
            try
            {
                thumb = await ShellIcons.RunOnStaAsync(() => TryLoadShellThumbnail(entry.FullPath, 360), token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception error) { Paths.Log("Preview thumbnail: " + error.Message); }

            if (_closed || token.IsCancellationRequested) return;
            PreviewKind = "Thumbnail";
            string kindLabel = string.IsNullOrEmpty(ext) ? I18n.T("preview.fileGeneric") : I18n.F("preview.fileExt", ext.TrimStart('.').ToUpperInvariant());
            _meta.Text = $"{kindLabel}  {FormatSize(entry.Length)}" + (modified.Length > 0 ? $"  {modified}" : "");
            RenderSummaryCard(thumb ?? entry.Icon, entry.Name, I18n.F("preview.summarySize", kindLabel, FormatSize(entry.Length)) + (modified.Length > 0 ? I18n.F("preview.summaryModified", modified) : ""), thumb != null);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!_closed && !token.IsCancellationRequested)
            {
                PreviewKind = "Error";
                _meta.Text = I18n.T("preview.unavailable");
                RenderSummaryCard(entry.Icon, entry.Name, error.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_loadCts, cts)) _loadCts = null;
            cts.Dispose();
            done.TrySetResult();
        }
    }

    private bool TryMountNativePreview(Guid clsid, string path)
    {
        DisposeActiveHost();
        var host = new PreviewHandlerHost(clsid, path)
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch
        };
        var resizeHint = new TextBlock
        {
            Text = I18n.T("preview.resizing"),
            Foreground = Palette.Muted,
            FontSize = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        host.ResizingOverlayChanged += resizing =>
        {
            if (ReferenceEquals(_activeHost, host))
                resizeHint.Visibility = resizing ? Visibility.Visible : Visibility.Collapsed;
        };
        var surface = new Grid { Background = Palette.Canvas };
        surface.Children.Add(resizeHint);
        surface.Children.Add(host);
        var frame = new Border
        {
            Background = Palette.Canvas,
            BorderBrush = Palette.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Child = surface
        };
        _body.Children.Clear();
        _body.Children.Add(frame);
        _body.UpdateLayout();
        if (host.LoadedSuccessfully)
        {
            _activeHost = host;
            return true;
        }
        _body.Children.Clear();
        host.UnloadHandler();
        host.Dispose();
        return false;
    }

    private void RenderImage(ImageSource source)
    {
        _body.Children.Clear();
        var frame = new Border
        {
            Background = Palette.Canvas,
            BorderBrush = Palette.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8),
            Child = new Image
            {
                Source = source,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        RenderOptions.SetBitmapScalingMode(frame, BitmapScalingMode.HighQuality);
        _body.Children.Add(frame);
    }

    private void RenderText(string content, bool monospace)
    {
        _body.Children.Clear();
        var editor = new TextBox
        {
            Text = content,
            IsReadOnly = true,
            IsReadOnlyCaretVisible = false,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BorderThickness = new Thickness(1),
            BorderBrush = Palette.Border,
            Background = Palette.Canvas,
            Foreground = Palette.Foreground,
            FontFamily = monospace ? Typography.Mono : Typography.Ui,
            FontSize = monospace ? 11.5 : 12.5,
            Padding = new Thickness(11, 9, 11, 9)
        };
        editor.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), PanelStyles.Scrollbar());
        _body.Children.Add(editor);
    }

    private void RenderSummaryCard(ImageSource? visual, string headline, string details, bool largeThumbnail = false)
    {
        _body.Children.Clear();
        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(16, 12, 16, 12)
        };
        if (visual != null)
        {
            var image = new Image
            {
                Source = visual,
                MaxWidth = largeThumbnail ? 280 : 64,
                MaxHeight = largeThumbnail ? 260 : 64,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 14)
            };
            RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
            stack.Children.Add(image);
        }
        stack.Children.Add(new TextBlock
        {
            Text = headline,
            FontSize = 13.5,
            FontWeight = Typography.HeadingWeight,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 6)
        });
        stack.Children.Add(new TextBlock
        {
            Text = details,
            FontSize = 11.5,
            Foreground = Palette.Muted,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 18
        });
        _body.Children.Add(stack);
    }

    private static (BitmapSource Image, int PixelWidth, int PixelHeight)? TryLoadImage(string path, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            byte[] bytes = ReadFileBytes(path, MaxImageBytes);
            if (bytes.Length == 0) return null;
            using var rawStream = new MemoryStream(bytes);
            var decoder = BitmapDecoder.Create(rawStream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            int origW = decoder.Frames[0].PixelWidth, origH = decoder.Frames[0].PixelHeight;
            using var imageStream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = imageStream;
            if (origW > 760) bitmap.DecodePixelWidth = 760;
            bitmap.EndInit();
            bitmap.Freeze();
            return (bitmap, origW, origH);
        }
        catch { return null; }
    }

    private static (string Text, bool Truncated)? TryLoadText(string path, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            bool truncated = stream.Length > MaxTextBytes;
            int toRead = (int)Math.Min(stream.Length, MaxTextBytes);
            byte[] buffer = new byte[toRead];
            int total = 0;
            while (total < toRead)
            {
                token.ThrowIfCancellationRequested();
                int read = stream.Read(buffer, total, toRead - total);
                if (read == 0) break;
                total += read;
            }
            if (total == 0) return (I18n.T("preview.emptyFile"), false);

            // Detect binary content in the first 4 KB (ignoring UTF-16 BOM).
            bool hasUtf16Bom = total >= 2 && ((buffer[0] == 0xFF && buffer[1] == 0xFE) || (buffer[0] == 0xFE && buffer[1] == 0xFF));
            if (!hasUtf16Bom)
            {
                int probeLength = Math.Min(total, 4096);
                for (int index = 0; index < probeLength; index++)
                {
                    if (buffer[index] == 0) return null;
                }
            }

            string decoded = DecodeText(buffer.AsSpan(0, total));
            return (decoded, truncated);
        }
        catch { return null; }
    }

    private static string DecodeText(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes[3..]);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return DecodeGbk(bytes);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern int MultiByteToWideChar(uint codePage, uint flags, ref byte multiByte, int byteCount, [Out] char[]? wideChar, int wideCount);

    private static string DecodeGbk(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0) return "";
        byte[] copy = bytes.ToArray();
        int chars = MultiByteToWideChar(936, 0, ref copy[0], copy.Length, null, 0);
        if (chars <= 0) return Encoding.UTF8.GetString(copy);
        char[] output = new char[chars];
        MultiByteToWideChar(936, 0, ref copy[0], copy.Length, output, output.Length);
        return new string(output);
    }

    private static byte[] ReadFileBytes(string path, long maxBytes)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length <= 0 || stream.Length > maxBytes) return [];
        byte[] data = new byte[stream.Length];
        int total = 0;
        while (total < data.Length)
        {
            int read = stream.Read(data, total, data.Length - total);
            if (read == 0) break;
            total += read;
        }
        return data;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint context, ref Guid iid, out IShellItemImageFactory? factory);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(nint handle);

    private static ImageSource? TryLoadShellThumbnail(string path, int size)
    {
        var iid = ImageFactoryIid;
        if (SHCreateItemFromParsingName(path, 0, ref iid, out var factory) != 0 || factory == null) return null;
        nint hbitmap = 0;
        try
        {
            int hr = factory.GetImage(new NativeSize { Width = size, Height = size }, 0x00000001u, out hbitmap);
            if (hr != 0 || hbitmap == 0) return null;
            var source = Imaging.CreateBitmapSourceFromHBitmap(hbitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            return source;
        }
        finally
        {
            if (hbitmap != 0) DeleteObject(hbitmap);
            Marshal.ReleaseComObject(factory);
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024d:0.#} KB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / (1024d * 1024):0.##} MB";
        return $"{bytes / (1024d * 1024 * 1024):0.##} GB";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeSize { public int Width; public int Height; }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig]
        int GetImage(NativeSize size, uint flags, out nint hbitmap);
    }
}
