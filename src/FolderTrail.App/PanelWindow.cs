using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using FolderTrail.Core;
using ExpandDirection = FolderTrail.Core.ExpandDirection;

namespace FolderTrail;

internal sealed class FolderPrefetch
{
    private readonly CancellationTokenSource _cts = new();
    internal string Path { get; }
    internal long CreatedAt { get; }
    internal Task<List<FileEntry>?> Task { get; }

    private FolderPrefetch(string path, Preferences preferencesSnapshot)
    {
        Path = path;
        CreatedAt = Environment.TickCount64;
        var token = _cts.Token;
        Task = System.Threading.Tasks.Task.Run<List<FileEntry>?>(() =>
        {
            try { return PanelWindow.EnumerateEntries(path, preferencesSnapshot, token, checkMode: false); }
            catch (OperationCanceledException) { return null; }
            catch (Exception error) { Paths.Log("Prefetch folder: " + error.Message); return null; }
        });
    }

    internal static FolderPrefetch Start(string path, Preferences preferences)
        => new(path, preferences.Copy());

    internal bool IsFreshFor(string path)
        => !_cts.IsCancellationRequested
           && Environment.TickCount64 - CreatedAt <= 3000
           && FileOperations.Same(Path, path);

    internal void Cancel()
    {
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }
}

internal sealed class PanelWindow : Window
{
    internal const double ShadowMargin = 6;
    private const double HeaderHeight = 64;
    private static DataTemplate? _listItemTemplate;
    private static DataTemplate? _gridItemTemplate;
    private readonly BrowserController _controller;
    private Preferences _preferences;
    private readonly ListBox _list;
    private readonly Border _card;
    private readonly Border _header;
    private readonly Border _shadowLayer;
    private readonly Canvas _inlineLayer;
    private readonly Button _pinButton;
    private readonly System.Windows.Shapes.Path _pinGlyph;
    private readonly Border _pinTopBar;
    private readonly Button _moreButton;
    private readonly Button _closeButton;
    private readonly TextBlock _titleBlock;
    private readonly TextBlock _emptyHint;
    private readonly Border _filterBar;
    private readonly TextBox _filterBox;
    private readonly TextBlock _filterPlaceholder;
    private readonly TextBlock _filterCount;
    private readonly TextBlock _count;
    private bool _elevated;
    private bool _filterOpen;
    private bool _syncingFilterBox;
    private bool _imeComposing;
    private bool _imeSessionActive;
    private int _imePendingKeys;
    private long _lastImeActivityAt;
    private readonly TranslateTransform _slide = new();
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private FileSystemWatcher? _watcher;
    private int _refreshQueued;
    private long _refreshSince;
    private CancellationTokenSource? _readCancellation;
    private CancellationTokenSource? _iconCancellation;
    private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _readFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _exactIconsFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private FolderPrefetch? _initialPrefetch;
    private ContextMenu? _backgroundMenu;
    private bool _backgroundMenuBuilt;
    internal Task ReadStarted => _readStarted.Task;
    internal Task ReadFinished => _readFinished.Task;
    internal Task ExactIconsFinished => _exactIconsFinished.Task;
    internal bool ReadCancelled { get; private set; }
    internal static int CheckReadDelayMilliseconds { get; set; }
    private bool _loading, _closed, _refreshPending, _retiring, _revealing, _selectionOverride, _restoreKeyboardFocus, _applyingEntries, _inDragDrop, _prefetchedApplied, _watcherStarted;
    private List<FileEntry>? _deferredExactIconEntries;
    private TaskCompletionSource? _deferredExactIconsTcs;
    private long _revealSince;
    private string? _activeBranch;
    private ExpandDirection? _activeDirection;
    private int _animationVersion;
    private ScreenRect? _physicalBounds;
    private Point? _dragStart;
    private string[]? _dragPaths;
    private string[]? _dropPaths;
    private bool _dropAllowed;
    private ListBoxItem? _dropTarget;
    private DropInsertionAdorner? _insertion;
    private ListBoxItem? _rightPressedItem;
    private FileEntry? _rightPressedEntry;
    private string? _clickedSuppressFolder;
    private List<FileEntry> _allEntries = [];
    private string _filterQuery = "";
    private string? _springFolderPath;
    private long _springSince;
    private long _lastAutoScrollAt;
    private FileEntry? _inlineEntry;
    private TextBox? _inlineBox;
    private TextBlock? _inlineError;
    private bool _inlineClosing;
    private sealed record DropPosition(string Target, ManualPlacement? Placement, ListBoxItem? Folder, Point? Start, Point End);
    internal string[] EntryNames => _list.Items.OfType<FileEntry>().Select(entry => entry.Name).ToArray();
    internal int SelectedCount => _list.SelectedItems.Count;
    internal FileEntry? SelectedEntry => _list.SelectedItem as FileEntry;
    internal string FilterQuery => _filterQuery;
    internal bool IsFilterOpen => _filterOpen;
    internal bool HasFilter => _filterOpen;
    internal bool IsImeBusy => _imeComposing
        || (_imeSessionActive && Environment.TickCount64 - _lastImeActivityAt < 12000)
        || Native.IsImeComposing()
        || (Environment.TickCount64 - _lastImeActivityAt < 280);
    internal int FilteredCount => _list.Items.Count;
    internal bool IsFolderClickSuppressed(string path) => _clickedSuppressFolder != null && FileOperations.Same(_clickedSuppressFolder, path);
    internal bool IsInlineRenaming => _inlineEntry != null;
    internal bool IsRetiring => _retiring;
    internal bool InDragDrop => _inDragDrop;
    internal string InlineRenameError => _inlineError?.Text ?? "";
    private bool _pressedWasSelected;
    private FileEntry? _pendingDeselect;
    private (string Target, bool Copy)? _desktopDrop;
    private double _naturalHeight = HeaderHeight + 80;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Ready => _ready.Task;
    internal int DesktopGestureId { get; set; }
    internal bool HasPresentedContent { get; private set; }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        HasPresentedContent = true;
        if (DesktopGestureId != 0)
            Paths.TraceInput($"Gesture {DesktopGestureId}: panel rendered, contentReady={Ready.IsCompleted}, centerHit={Native.DescribeWindowAt(CardBounds.Center)}.");
    }
    internal int Level { get; }
    internal LevelState State { get; }
    internal int EntryCount { get; private set; }
    internal Color CardColor => (_card.Background as SolidColorBrush)?.Color ?? default;
    internal Color ScrollbarColor => (VisualDescendants(_list).OfType<Thumb>().FirstOrDefault()?.Background as SolidColorBrush)?.Color ?? default;
    internal double ScrollableHeight => FindScroll()?.ScrollableHeight ?? 0;
    internal bool HeaderButtonsUseHandCursor => _pinButton.Cursor == Cursors.Hand && _moreButton.Cursor == Cursors.Hand && _closeButton.Cursor == Cursors.Hand;
    internal bool PinButtonHasLocalBackground => _pinButton.ReadLocalValue(BackgroundProperty) != DependencyProperty.UnsetValue;
    internal bool PinVisualPinned => BranchVisual.GetIsPinned(_pinButton);
    internal bool PinVisualTopmost => BranchVisual.GetIsTopmostPinned(_pinButton);
    internal ScreenRect SourceRow { get; set; }
    internal ExpandDirection ActualDirection { get; private set; }
    internal void UpdatePreferences(Preferences preferences) => _preferences = preferences;

    private static bool _renderPipelineWarmed;

    internal static void WarmUpTemplates()
    {
        _ = MakeTemplate(false);
        _ = MakeTemplate(true);
        _ = ShellIcons.For("", true);
        _ = ShellIcons.For("", false, true);
    }

    internal static void WarmUpRenderPipeline()
    {
        if (_renderPipelineWarmed) return;
        _renderPipelineWarmed = true;
        try
        {
            // Off-screen warm-up of WPF's layered window surface, DropShadowEffect shader, ListBox/ScrollBar/TextBox
            // templates and ClearType font atlas so the very first user right-drag opens as smoothly as subsequent ones.
            var list = new ListBox
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                ItemTemplate = MakeTemplate(false),
                ItemContainerStyle = PanelStyles.Row(false, 288, 4),
                ItemsSource = new[] { new FileEntry("C:\\WarmUp", "径览预热", true, ShellIcons.For("", true)) }
            };
            list.Resources.Add(typeof(ScrollBar), PanelStyles.Scrollbar());
            var headerBtn = new Button { Style = PanelStyles.HeaderButton(), Content = "×" };
            var shadow = new Border
            {
                Margin = new Thickness(ShadowMargin),
                CornerRadius = new CornerRadius(9),
                Background = Palette.Background,
                CacheMode = new BitmapCache { RenderAtScale = Native.Scale },
                Effect = new DropShadowEffect { BlurRadius = 16, ShadowDepth = 4, Opacity = 0.22, Color = Colors.Black }
            };
            var card = new Border
            {
                Margin = new Thickness(ShadowMargin),
                CornerRadius = new CornerRadius(9),
                Background = Palette.Background,
                BorderBrush = Palette.ActiveBorder,
                BorderThickness = new Thickness(1),
                Child = new DockPanel { Children = { headerBtn, list } }
            };
            DockPanel.SetDock(headerBtn, Dock.Top);
            var grid = new Grid();
            grid.Children.Add(shadow);
            grid.Children.Add(card);
            var probe = new Window
            {
                Width = 288,
                Height = 160,
                Left = -10000,
                Top = -10000,
                Opacity = 0,
                WindowStyle = WindowStyle.None,
                ResizeMode = ResizeMode.NoResize,
                AllowsTransparency = true,
                ShowActivated = false,
                ShowInTaskbar = false,
                Background = Brushes.Transparent,
                FontFamily = Typography.Ui,
                FontSize = 12,
                Content = grid
            };
            Typography.Apply(probe);
            probe.Show();
            probe.UpdateLayout();
            probe.Close();
        }
        catch { }
    }

    internal PanelWindow(BrowserController controller, Preferences preferences, int level, LevelState state, FolderPrefetch? initialPrefetch = null, bool initiallyElevated = false)
    {
        _controller = controller; _preferences = preferences; Level = level; State = state;
        _initialPrefetch = initialPrefetch;
        _elevated = initiallyElevated;
        ActualDirection = state.Direction;
        Title = I18n.F("panel.title", Paths.DisplayName(state.Path));
        Width = preferences.PanelWidth + 2 * ShadowMargin; Height = HeaderHeight + 80;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        ShowInTaskbar = Program.UiCheck && !controller.Checking; ShowActivated = false; Topmost = controller.ShouldPanelsBeTopmost;
        Background = Brushes.Transparent; Foreground = Palette.Foreground;
        FontFamily = Typography.Ui; FontSize = 12;
        Typography.Apply(this);
        UseLayoutRounding = true; SnapsToDevicePixels = true;

        _card = new Border
        {
            Margin = new Thickness(ShadowMargin), CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1), BorderBrush = initiallyElevated ? Palette.ActiveBorder : Palette.Border, Background = Palette.Background,
            RenderTransform = _slide
        };
        var layers = new Grid();
        _shadowLayer = new Border
        {
            Margin = new Thickness(ShadowMargin),
            CornerRadius = new CornerRadius(9),
            Background = Palette.Background,
            IsHitTestVisible = false,
            RenderTransform = _slide,
            CacheMode = new BitmapCache { RenderAtScale = Native.Scale },
            Effect = new DropShadowEffect
            {
                BlurRadius = initiallyElevated ? 16 : 10,
                ShadowDepth = initiallyElevated ? 4 : 2,
                Opacity = initiallyElevated ? (Palette.Dark ? 0.36 : 0.22) : (Palette.Dark ? 0.22 : 0.14),
                Color = Colors.Black
            }
        };
        layers.Children.Add(_shadowLayer);
        layers.Children.Add(_card);
        _inlineLayer = new Canvas { Background = Brushes.Transparent, Visibility = Visibility.Collapsed, RenderTransform = _slide, Margin = new Thickness(ShadowMargin) };
        layers.Children.Add(_inlineLayer);

        SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            if (_physicalBounds is { } pending) Native.SetWindowBoundsPhysical(hwnd, pending);
            _shadowLayer.CacheMode = new BitmapCache { RenderAtScale = Native.ScaleForWindow(hwnd) };
        };

        var dock = new DockPanel(); _card.Child = dock; Content = new AdornerDecorator { Child = layers };

        // Compact draggable header: folder name, concise summary, overflow menu and single-level close button.
        var header = _header = new Border
        {
            Height = HeaderHeight, Background = Palette.Header,
            CornerRadius = new CornerRadius(8, 8, 0, 0), BorderBrush = Palette.Border,
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        header.MouseLeftButtonDown += OnHeaderMouseDown;
        var headerGrid = new Grid { Margin = new Thickness(13, 10, 8, 8) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition());
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.Children.Add(new Border { Background = Palette.Accent, CornerRadius = new CornerRadius(1), Margin = new Thickness(0, 1, 0, 1) });

        var details = new StackPanel { Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(details, 1); headerGrid.Children.Add(details);
        _titleBlock = new TextBlock { Text = Paths.DisplayName(state.Path), FontSize = 13.5, FontWeight = Typography.HeadingWeight, TextTrimming = TextTrimming.CharacterEllipsis };
        details.Children.Add(_titleBlock);
        _count = new TextBlock { Foreground = Palette.Muted, FontSize = 10.5, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Text = I18n.T("panel.loading") };
        details.Children.Add(_count);

        var buttonStyle = PanelStyles.HeaderButton();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -1, 0, 0) };

        // Unified 1.35px stroke-weight minimalist vector glyphs for Pin (3-state: None / Desktop / Topmost), More, and Close.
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
        _pinButton = new Button { Content = pinVisual, Style = buttonStyle };
        _pinGlyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new Binding("Foreground") { Source = _pinButton });
        _pinTopBar.SetBinding(Border.BackgroundProperty, new Binding("Foreground") { Source = _pinButton });
        System.Windows.Automation.AutomationProperties.SetName(_pinButton, I18n.T("panel.pinAccessible"));
        _pinButton.Click += (_, _) => _controller.CyclePinMode();
        _pinButton.PreviewMouseRightButtonUp += (_, args) =>
        {
            if (_controller.PinMode != PinMode.None)
            {
                _controller.SetPinMode(PinMode.None);
                args.Handled = true;
            }
        };

        var moreGlyph = new System.Windows.Shapes.Path
        {
            Width = 12, Height = 12, Stretch = Stretch.Uniform,
            Data = Geometry.Parse("M2,6 A1.1,1.1 0 1 1 2,5.99 Z M6,6 A1.1,1.1 0 1 1 6,5.99 Z M10,6 A1.1,1.1 0 1 1 10,5.99 Z")
        };
        _moreButton = new Button { Content = moreGlyph, Style = buttonStyle, Margin = new Thickness(2, 0, 0, 0) };
        moreGlyph.SetBinding(System.Windows.Shapes.Shape.FillProperty, new Binding("Foreground") { Source = _moreButton });
        System.Windows.Automation.AutomationProperties.SetName(_moreButton, I18n.T("panel.moreAccessible"));
        _moreButton.Click += (_, _) =>
        {
            var menu = EnsureBackgroundMenu();
            menu.PlacementTarget = _moreButton;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        };

        var closeGlyph = new System.Windows.Shapes.Path
        {
            Width = 10, Height = 10, Stretch = Stretch.Uniform,
            Data = Geometry.Parse("M1.5,1.5 L8.5,8.5 M8.5,1.5 L1.5,8.5"),
            StrokeThickness = 1.35, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
        };
        _closeButton = new Button { Content = closeGlyph, Style = buttonStyle, Margin = new Thickness(2, 0, 0, 0) };
        closeGlyph.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, new Binding("Foreground") { Source = _closeButton });
        System.Windows.Automation.AutomationProperties.SetName(_closeButton, Level == 0 ? I18n.T("panel.closeAllAccessible") : I18n.T("panel.collapseAccessible"));
        _closeButton.Click += (_, _) => _controller.CollapseFrom(this, false);

        actions.Children.Add(_pinButton);
        actions.Children.Add(_moreButton);
        actions.Children.Add(_closeButton);
        Grid.SetColumn(actions, 2); headerGrid.Children.Add(actions);

        header.Child = headerGrid; DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header);

        // Zero-footprint type-to-filter bar: invisible until the user types characters.
        // Uses a genuine TextBox once opened so Windows TSF IME (Space/Backspace/candidates) is strictly isolated from panel shortcuts.
        _filterBox = new TextBox
        {
            FontFamily = Typography.Ui,
            FontSize = 12,
            Foreground = Palette.Foreground,
            CaretBrush = Palette.Foreground,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 1, 0, 1),
            VerticalContentAlignment = VerticalAlignment.Center
        };
        System.Windows.Automation.AutomationProperties.SetName(_filterBox, I18n.T("panel.filterAccessible"));
        _filterPlaceholder = new TextBlock
        {
            Text = I18n.T("panel.filterPlaceholder"),
            FontSize = 11,
            Foreground = Palette.Muted,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        var filterInputHost = new Grid { VerticalAlignment = VerticalAlignment.Center };
        filterInputHost.Children.Add(_filterPlaceholder);
        filterInputHost.Children.Add(_filterBox);

        _filterBox.TextChanged += (_, _) =>
        {
            if (_syncingFilterBox) return;
            _filterQuery = _filterBox.Text;
            _imeSessionActive = false;
            _lastImeActivityAt = Environment.TickCount64;
            ApplyCurrentFilter(selectFirst: _filterQuery.Length > 0);
        };
        _filterBox.PreviewKeyDown += async (_, keyArgs) =>
        {
            if (_imeComposing || Native.IsImeComposing()) return;
            Key k = keyArgs.Key == Key.ImeProcessed ? keyArgs.ImeProcessedKey : keyArgs.Key;
            if (k == Key.Escape)
            {
                keyArgs.Handled = true;
                ClearFilter();
                return;
            }
            if (k == Key.Down || k == Key.Up)
            {
                keyArgs.Handled = true;
                MoveFilterSelection(k == Key.Down ? 1 : -1);
                return;
            }
            if (k == Key.Enter && SelectedEntry is { } picked)
            {
                keyArgs.Handled = true;
                await OpenEntryByKeyboardAsync(picked);
            }
        };

        _filterCount = new TextBlock { FontSize = 10.5, Foreground = Palette.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) };
        var clearFilter = new Button { Content = "×", Style = buttonStyle, Width = 20, Height = 20, FontSize = 13 };
        System.Windows.Automation.AutomationProperties.SetName(clearFilter, I18n.T("panel.filterClearAccessible"));
        clearFilter.Click += (_, _) => ClearFilter();
        var filterRow = new DockPanel();
        var filterIcon = new TextBlock { Text = "⌕", FontSize = 12, Foreground = Palette.Accent, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        DockPanel.SetDock(filterIcon, Dock.Left); filterRow.Children.Add(filterIcon);
        DockPanel.SetDock(clearFilter, Dock.Right); filterRow.Children.Add(clearFilter);
        DockPanel.SetDock(_filterCount, Dock.Right); filterRow.Children.Add(_filterCount);
        filterRow.Children.Add(filterInputHost);
        _filterBar = new Border
        {
            Background = Palette.Header,
            BorderBrush = Palette.Border,
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(11, 4, 7, 4),
            Visibility = Visibility.Collapsed,
            Child = filterRow
        };
        DockPanel.SetDock(_filterBar, Dock.Top); dock.Children.Add(_filterBar);

        _list = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Palette.Foreground, SelectionMode = SelectionMode.Extended, Padding = new Thickness(5, 6, 5, 6), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        System.Windows.Automation.AutomationProperties.SetName(_list, I18n.F("panel.listAccessible", Paths.DisplayName(state.Path)));
        _list.Resources.Add(typeof(ScrollBar), PanelStyles.Scrollbar());
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_list, ScrollBarVisibility.Auto);
        ScrollViewer.SetCanContentScroll(_list, true);
        VirtualizingPanel.SetIsVirtualizing(_list, true); VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        _list.ItemTemplate = MakeTemplate(preferences.Grid); _list.ItemContainerStyle = MakeContainerStyle();
        if (preferences.Grid)
        {
            var tiles = new FrameworkElementFactory(typeof(VirtualizingTilePanel));
            _list.ItemsPanel = new ItemsPanelTemplate(tiles);
        }
        _list.ItemContainerGenerator.StatusChanged += (_, _) => UpdateBranchHighlight();
        _list.SelectionChanged += (_, _) =>
        {
            CaptureState();
            UpdateCount();
            if (_list.SelectedItems.Count >= 2) _controller.CancelCandidate(this);
            if (_controller.IsPreviewOpen && _list.SelectedItems.Count == 1 && _list.SelectedItem is FileEntry previewEntry)
                _controller.SyncPreviewSelection(this, previewEntry);
        };
        PreviewKeyDown += OnKeyDown;
        PreviewTextInput += OnPreviewTextInput;
        TextCompositionManager.AddPreviewTextInputStartHandler(this, OnPreviewTextInputStart);
        TextCompositionManager.AddPreviewTextInputUpdateHandler(this, OnPreviewTextInputUpdate);
        _list.AllowDrop = true;
        _list.DragOver += OnDragOver; _list.Drop += OnDrop;
        _card.AllowDrop = true;
        _card.DragOver += OnDragOver; _card.Drop += OnDrop;
        _card.DragLeave += (_, _) => ClearDropFeedback();
        _list.PreviewMouseLeftButtonDown += OnListBlankDown;
        _list.PreviewMouseMove += OnDragMove;
        _list.QueryContinueDrag += OnQueryContinueDrag;
        var lazyMenuShell = new ContextMenu();
        _backgroundMenu = lazyMenuShell;
        _list.ContextMenu = lazyMenuShell;
        _list.ContextMenuOpening += OnContextMenuOpening;
        header.ContextMenu = lazyMenuShell;
        header.ContextMenuOpening += OnContextMenuOpening;
        _list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) =>
        {
            if (IsInlineRenaming) CancelInlineRename();
            CaptureState(); UpdateBranchHighlight(); _controller.CancelCandidate(this);
            Dispatcher.BeginInvoke(new Action(RefreshHoverAtCursor), DispatcherPriority.Background);
        }));
        var contentHost = new Grid();
        contentHost.Children.Add(_list);
        _emptyHint = new TextBlock
        {
            Text = I18n.T("panel.emptyFolder"),
            Foreground = Palette.Muted,
            FontSize = 11.5,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed
        };
        contentHost.Children.Add(_emptyHint);
        dock.Children.Add(contentHost);
        _card.MouseEnter += (_, _) => _controller.AutoFocusPanelOnHover(this);
        Activated += (_, _) => _controller.OnPanelActivated(this);

        // If background prefetch already finished before Show(), bind entries and compute exact final height
        // before the HWND is even created, avoiding a 144px -> full-height reallocation flash on the first layer.
        if (_initialPrefetch is { } readyPrefetch && readyPrefetch.IsFreshFor(State.Path) && readyPrefetch.Task.IsCompletedSuccessfully && readyPrefetch.Task.Result is { } readyEntries)
        {
            _initialPrefetch = null;
            ApplyEntriesSnapshot(readyEntries, deferBackgroundWork: !controller.Checking && _preferences.Animations && SystemParameters.ClientAreaAnimation);
            _prefetchedApplied = true;
        }

        Loaded += async (_, _) =>
        {
            try
            {
                if (_prefetchedApplied)
                {
                    _readStarted.TrySetResult();
                    _readFinished.TrySetResult();
                    if (State.ScrollOffset > 0) FindScroll()?.ScrollToVerticalOffset(State.ScrollOffset);
                    UpdateBranchHighlight();
                    if (_controller.Checking || !_preferences.Animations || !SystemParameters.ClientAreaAnimation)
                        EnsureWatcherStarted();
                }
                else
                {
                    await ReloadAsync();
                    if (_controller.Checking || !_preferences.Animations || !SystemParameters.ClientAreaAnimation)
                        EnsureWatcherStarted();
                }
            }
            finally { _ready.TrySetResult(); }
        };
        Closed += (_, _) => { _closed = true; CancelInlineRename(); _readCancellation?.Cancel(); CancelIconLoading(); _watcher?.Dispose(); _refreshTimer.Stop(); _ready.TrySetResult(); _exactIconsFinished.TrySetResult(); _deferredExactIconsTcs?.TrySetResult(); };
        _refreshTimer.Tick += async (_, _) => { _refreshTimer.Stop(); await ReloadAsync(); _controller.CheckMissingDirectories(); };
    }

    private void OnHeaderMouseDown(object sender, MouseButtonEventArgs args)
    {
        if (_controller.Checking || _controller.Busy || IsInlineRenaming) return;
        if (args.OriginalSource is DependencyObject source && FindAncestor<Button>(source) != null) return;
        _controller.BeginHeaderDrag(this, Native.Cursor());
    }

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs args)
    {
        if (_controller.GestureArmed || _controller.ShouldSuppressContextMenu || IsInlineRenaming)
        {
            args.Handled = true;
            return;
        }
        EnsureBackgroundMenu();
    }

    private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
    {
        for (DependencyObject? node = current; node != null; node = VisualTreeHelper.GetParent(node))
            if (node is T match) return match;
        return null;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _shadowLayer.CacheMode = new BitmapCache { RenderAtScale = Math.Max(1, newDpi.DpiScaleX) };
    }

    private static bool MatchesBranch(FileEntry entry, string? path)
        => path != null && (FileOperations.Same(entry.FullPath, path) || (entry.ShortcutTarget != null && FileOperations.Same(entry.ShortcutTarget, path)));

    private Style MakeContainerStyle()
    {
        var style = new Style(typeof(ListBoxItem), PanelStyles.Row(_preferences.Grid, _preferences.PanelWidth, _preferences.GridColumns));
        style.Setters.Add(new EventSetter(MouseEnterEvent, new MouseEventHandler(OnItemEnter)));
        style.Setters.Add(new EventSetter(MouseLeaveEvent, new MouseEventHandler(OnItemLeave)));
        style.Setters.Add(new EventSetter(PreviewMouseDownEvent, new MouseButtonEventHandler(OnItemPreviewMouseDown)));
        style.Setters.Add(new EventSetter(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnItemDown)));
        style.Setters.Add(new EventSetter(MouseLeftButtonDownEvent, new MouseButtonEventHandler(OnItemPressed)) { HandledEventsToo = true });
        style.Setters.Add(new EventSetter(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(OnItemLeftUp)));
        style.Setters.Add(new EventSetter(PreviewMouseRightButtonDownEvent, new MouseButtonEventHandler(OnItemRightDown)));
        style.Setters.Add(new EventSetter(PreviewMouseRightButtonUpEvent, new MouseButtonEventHandler(OnItemRightUp)));
        style.Setters.Add(new EventSetter(Control.MouseDoubleClickEvent, new MouseButtonEventHandler(OnItemDoubleClick)));
        style.Setters.Add(new EventSetter(FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is ListBoxItem item) ApplyBranchVisual(item);
        })));
        return style;
    }

    private void OnItemPreviewMouseDown(object sender, MouseButtonEventArgs args)
    {
        if (args.ChangedButton != MouseButton.Middle) return;
        if (_controller.Checking || _controller.Busy || IsInlineRenaming) return;
        if (sender is ListBoxItem { DataContext: FileEntry entry })
        {
            args.Handled = true;
            _controller.TogglePreviewFor(this, entry);
        }
    }

    private static DataTemplate MakeTemplate(bool grid)
    {
        if (grid && _gridItemTemplate != null) return _gridItemTemplate;
        if (!grid && _listItemTemplate != null) return _listItemTemplate;
        var template = new DataTemplate(typeof(FileEntry));
        var layout = new FrameworkElementFactory(grid ? typeof(StackPanel) : typeof(DockPanel));
        // Deliberately no hover ToolTip on entries so hovering never obscures neighboring files.
        var icon = new FrameworkElementFactory(typeof(Image)); icon.SetBinding(Image.SourceProperty, new Binding(nameof(FileEntry.Icon)));
        icon.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
        icon.SetValue(FrameworkElement.WidthProperty, grid ? 30d : 16d); icon.SetValue(FrameworkElement.HeightProperty, grid ? 30d : 16d);
        if (grid)
        {
            var iconHost = new FrameworkElementFactory(typeof(Grid));
            iconHost.SetValue(FrameworkElement.WidthProperty, 32d);
            iconHost.SetValue(FrameworkElement.HeightProperty, 32d);
            iconHost.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 0, 3));
            iconHost.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            icon.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            iconHost.AppendChild(icon);
            var badge = new FrameworkElementFactory(typeof(TextBlock));
            badge.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileEntry.BadgeGlyph)));
            badge.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(FileEntry.BadgeVisibility)));
            badge.SetValue(TextBlock.FontSizeProperty, 9.5);
            badge.SetValue(TextBlock.ForegroundProperty, Palette.Muted);
            badge.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            badge.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Bottom);
            badge.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, -1, -2));
            iconHost.AppendChild(badge);
            layout.AppendChild(iconHost);
        }
        else
        {
            icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
            icon.SetValue(DockPanel.DockProperty, Dock.Left);
            layout.AppendChild(icon);
            var badge = new FrameworkElementFactory(typeof(TextBlock));
            badge.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileEntry.BadgeGlyph)));
            badge.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(FileEntry.BadgeVisibility)));
            badge.SetValue(TextBlock.FontSizeProperty, 10.5);
            badge.SetValue(TextBlock.ForegroundProperty, Palette.Muted);
            badge.SetValue(FrameworkElement.MarginProperty, new Thickness(6, 0, 0, 0));
            badge.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            badge.SetValue(DockPanel.DockProperty, Dock.Right);
            layout.AppendChild(badge);
        }
        var name = new FrameworkElementFactory(typeof(TextBlock)); name.Name = "PART_EntryName";
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileEntry.Name)));
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis); name.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        if (grid)
        {
            name.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center);
            name.SetValue(TextBlock.FontSizeProperty, 10.5);
            name.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
            name.SetValue(TextBlock.LineHeightProperty, 13.5);
            name.SetValue(TextBlock.LineStackingStrategyProperty, LineStackingStrategy.BlockLineHeight);
            name.SetValue(FrameworkElement.MaxHeightProperty, 27d);
        }
        layout.AppendChild(name); template.VisualTree = layout; template.Seal();
        if (grid) _gridItemTemplate = template;
        else _listItemTemplate = template;
        return template;
    }

    internal void SetPinnedVisual(PinMode mode)
    {
        bool pinned = mode != PinMode.None;
        bool topmost = mode == PinMode.Topmost;
        BranchVisual.SetIsPinned(_pinButton, pinned);
        BranchVisual.SetIsTopmostPinned(_pinButton, topmost);
        _pinGlyph.RenderTransform = pinned ? new RotateTransform(-45) : Transform.Identity;
        _pinGlyph.Margin = topmost ? new Thickness(0, 2, 0, 0) : new Thickness(0);
        _pinTopBar.Visibility = topmost ? Visibility.Visible : Visibility.Collapsed;
        string tip = mode switch
        {
            PinMode.Desktop => I18n.T("panel.pinTip.desktop"),
            PinMode.Topmost => I18n.T("panel.pinTip.topmost"),
            _ => I18n.T("panel.pinTip.unpinned")
        };
        _pinButton.ToolTip = tip;
        System.Windows.Automation.AutomationProperties.SetName(_pinButton, tip);
    }

    internal void RefreshLocalization()
    {
        if (_closed || _retiring) return;
        Title = I18n.F("panel.title", Paths.DisplayName(State.Path));
        System.Windows.Automation.AutomationProperties.SetName(_moreButton, I18n.T("panel.moreAccessible"));
        System.Windows.Automation.AutomationProperties.SetName(_closeButton, Level == 0 ? I18n.T("panel.closeAllAccessible") : I18n.T("panel.collapseAccessible"));
        System.Windows.Automation.AutomationProperties.SetName(_filterBox, I18n.T("panel.filterAccessible"));
        _filterPlaceholder.Text = I18n.T("panel.filterPlaceholder");
        System.Windows.Automation.AutomationProperties.SetName(_list, I18n.F("panel.listAccessible", Paths.DisplayName(State.Path)));
        SetPinnedVisual(_controller.PinMode);
        if (_backgroundMenu != null)
        {
            _backgroundMenu.Items.Clear();
            _backgroundMenuBuilt = false;
        }
        UpdateEmptyState(_list.Items.Count);
        UpdateCount();
        if (_filterOpen)
            _filterCount.Text = _filterQuery.Length == 0 ? I18n.F("panel.filterCount.all", _allEntries.Count) : _list.Items.Count == 0 ? I18n.T("panel.filterCount.none") : $"{_list.Items.Count}/{_allEntries.Count}";
    }

    internal void SetElevated(bool elevated)
    {
        _elevated = elevated;
        var desiredBorder = elevated ? Palette.ActiveBorder : Palette.Border;
        if (_dropTarget == null && !ReferenceEquals(_card.BorderBrush, desiredBorder))
            _card.BorderBrush = desiredBorder;
        if (_shadowLayer.Effect is DropShadowEffect shadow)
        {
            double blur = elevated ? 16 : 10;
            double depth = elevated ? 4 : 2;
            double opacity = elevated ? (Palette.Dark ? 0.36 : 0.22) : (Palette.Dark ? 0.22 : 0.14);
            if (Math.Abs(shadow.BlurRadius - blur) > 0.01) shadow.BlurRadius = blur;
            if (Math.Abs(shadow.ShadowDepth - depth) > 0.01) shadow.ShadowDepth = depth;
            if (Math.Abs(shadow.Opacity - opacity) > 0.001) shadow.Opacity = opacity;
        }
    }

    internal void SetTopmostMode(bool topmost)
    {
        if (!_closed && !_retiring && Topmost != topmost) Topmost = topmost;
    }

    internal bool IsEffectivelyVisible
        => !_closed && !_retiring && IsVisible && WindowState != WindowState.Minimized
           && ((_revealing && Environment.TickCount64 - _revealSince <= 650) || Opacity >= 0.85)
           && Native.IsWindowEffectivelyVisible(new WindowInteropHelper(this).Handle);

    internal void HealStalledReveal(long now)
    {
        if (_closed || _retiring || !IsVisible) return;
        if (_revealing && now - _revealSince > 650)
        {
            _revealing = false;
            _card.CacheMode = null;
            if (Opacity < 0.85)
            {
                BeginAnimation(OpacityProperty, null);
                Opacity = 1;
                Paths.Log($"Watchdog healed stalled reveal opacity on panel {Paths.DisplayName(State.Path)}.");
            }
            OnRevealSettled();
        }
    }

    internal ScreenRect HeaderBounds => Bounds(_header);

    internal void ActivateForHover()
    {
        if (_closed || _retiring || !IsVisible || _controller.Checking || IsInlineRenaming) return;
        if (Native.PrimaryButtonDown || Native.SecondaryButtonDown) return;
        if (!IsActive) Activate();
        if (!_list.IsKeyboardFocusWithin)
            FocusWithoutChangingSelection(null, preserveScroll: true);
    }

    internal void SetActiveBranch(string? path, ExpandDirection? direction = null)
    {
        _activeBranch = path;
        _activeDirection = direction;
        UpdateBranchHighlight();
    }

    private void ApplyBranchVisual(ListBoxItem item)
    {
        bool active = item.DataContext is FileEntry entry && MatchesBranch(entry, _activeBranch);
        BranchVisual.SetIsActive(item, active);
        BranchVisual.SetDirectionGlyph(item, active && _activeDirection is { } dir ? BrowserController.DirectionGlyph(dir) : "");
    }

    private void UpdateBranchHighlight()
    {
        foreach (var item in VisualDescendants(_list).OfType<ListBoxItem>()) ApplyBranchVisual(item);
    }

    private void OnItemEnter(object sender, MouseEventArgs args)
    {
        if (_retiring || IsInlineRenaming || sender is not ListBoxItem { DataContext: FileEntry entry } item) return;
        if (_clickedSuppressFolder != null && !FileOperations.Same(_clickedSuppressFolder, entry.FullPath))
            _clickedSuppressFolder = null;
        if (entry.IsNavigableDirectory && !IsFolderClickSuppressed(entry.FullPath) && _list.SelectedItems.Count < 2 && !Native.ControlDown && !Native.ShiftDown && AccessPolicy.Allows(entry.NavigablePath))
            _controller.Candidate(this, entry, Bounds(item));
    }
    private void OnItemLeave(object sender, MouseEventArgs args)
    {
        if (sender is ListBoxItem { DataContext: FileEntry entry } && IsFolderClickSuppressed(entry.FullPath))
            _clickedSuppressFolder = null;
        _controller.CancelCandidate(this);
    }
    private void OnListBlankDown(object sender, MouseButtonEventArgs args)
    {
        if (_controller.Checking || _controller.Busy || IsInlineRenaming) return;
        if (args.OriginalSource is not DependencyObject source) return;
        if (FindAncestor<ListBoxItem>(source) != null || FindAncestor<ScrollBar>(source) != null) return;
        if (_list.SelectedItems.Count > 0)
        {
            _list.SelectedItems.Clear();
            _pendingDeselect = null;
        }
    }

    private void OnItemDown(object sender, MouseButtonEventArgs args)
    {
        if (_controller.Checking || _controller.Busy || IsInlineRenaming || sender is not ListBoxItem { DataContext: FileEntry pressed } pressedItem) return;
        // Left-button is exclusively for selection and native file drag-and-drop (never direction hold).
        _dragStart = args.GetPosition(_list);
        _pressedWasSelected = pressedItem.IsSelected;
        _pendingDeselect = args.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None && pressedItem.IsSelected && _list.SelectedItems.Count == 1
            ? pressed
            : null;
        _dragPaths = _pressedWasSelected ? SelectedPaths() : [pressed.FullPath];
        // Clicking a folder suppresses hover expansion while the pointer stays on that folder.
        if (pressed.IsNavigableDirectory)
        {
            _clickedSuppressFolder = pressed.FullPath;
            _controller.CancelCandidate(this);
        }
        else _clickedSuppressFolder = null;
        if (Program.UiCheck) Paths.Log("Drag press: " + pressed.Name + "; list=" + _dragStart + "; screen=" + Native.Cursor());
    }
    private void OnItemPressed(object sender, MouseButtonEventArgs args)
    {
        // Capture the native Ctrl/Shift selection after ListBoxItem processes the press.
        // Later MouseEnter selection changes must never replace the pressed drag source.
        if (_dragStart == null || _pressedWasSelected || sender is not ListBoxItem { DataContext: FileEntry entry }) return;
        string[] selected = SelectedPaths();
        if (selected.Contains(entry.FullPath, StringComparer.OrdinalIgnoreCase)) _dragPaths = selected;
    }
    private void OnItemLeftUp(object sender, MouseButtonEventArgs args)
    {
        var pending = _pendingDeselect;
        _pendingDeselect = null;
        if (pending == null || _controller.Checking || _controller.Busy || _controller.Dragging || IsInlineRenaming) return;
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (sender is ListBoxItem { DataContext: FileEntry entry } && ReferenceEquals(entry, pending) && _list.SelectedItems.Count == 1)
        {
            _list.SelectedItems.Remove(entry);
            args.Handled = true;
        }
    }
    private void OnItemDoubleClick(object sender, MouseButtonEventArgs args)
    {
        _pendingDeselect = null;
        if (_controller.Checking || IsInlineRenaming) return;
        if (args.ChangedButton != MouseButton.Left || sender is not ListBoxItem { DataContext: FileEntry entry } item) return;
        if (entry.IsNavigableDirectory) _controller.OpenChild(this, entry.NavigablePath, Bounds(item), ExpandDirection.Right, false, entry.FullPath);
        else if (entry.ShortcutError != null) _controller.ShowItemTip(entry.ShortcutError, Bounds(item).Center);
        else _controller.OpenFile(entry.FullPath);
        args.Handled = true;
    }

    private void OnItemRightDown(object sender, MouseButtonEventArgs args)
    {
        if (_controller.Checking || _controller.Busy || _controller.GestureArmed || IsInlineRenaming) { args.Handled = true; return; }
        if (sender is not ListBoxItem { DataContext: FileEntry entry } item) return;
        if (!item.IsSelected) { _list.SelectedItems.Clear(); item.IsSelected = true; }
        _rightPressedItem = item;
        _rightPressedEntry = entry;
        if (Keyboard.Modifiers == ModifierKeys.None && entry.IsNavigableDirectory && AccessPolicy.Allows(entry.NavigablePath))
        {
            var icon = VisualDescendants(item).OfType<Image>().FirstOrDefault();
            _controller.BeginRightGesture(this, entry, Bounds(item), Native.Cursor(), icon == null ? Bounds(item).Center : Bounds(icon).Center);
        }
        // Delay opening the context menu until right-button-up so right-drag gestures never pop a menu.
        args.Handled = true;
    }

    private void OnItemRightUp(object sender, MouseButtonEventArgs args)
    {
        var item = _rightPressedItem;
        var entry = _rightPressedEntry;
        _rightPressedItem = null;
        _rightPressedEntry = null;
        if (_controller.Checking || _controller.Busy || _controller.GestureArmed || _controller.ShouldSuppressContextMenu || IsInlineRenaming)
        {
            args.Handled = true;
            return;
        }
        if (item == null || entry == null || !ReferenceEquals(sender, item)) return;
        var menu = BuildItemMenu(item, entry);
        menu.PlacementTarget = item;
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
        args.Handled = true;
    }

    private ContextMenu BuildItemMenu(ListBoxItem item, FileEntry entry)
    {
        var menu = PanelStyles.ApplyContextMenuTheme(new ContextMenu());
        void Add(string title, Action action, string? gesture = null)
        {
            var command = new MenuItem { Header = title, InputGestureText = gesture ?? "" };
            command.Click += (_, _) => action();
            menu.Items.Add(command);
        }
        void OpenItem()
        {
            if (entry.IsNavigableDirectory) _controller.OpenChild(this, entry.NavigablePath, Bounds(item), ExpandDirection.Right, false, entry.FullPath);
            else if (entry.ShortcutError != null) _controller.ShowItemTip(entry.ShortcutError, Bounds(item).Center);
            else _controller.OpenFile(entry.FullPath);
        }
        Add(I18n.T("panel.menu.open"), OpenItem);
        Add(I18n.T("panel.menu.quickPreview"), () => _controller.TogglePreviewFor(this, entry), I18n.T("panel.menu.quickPreviewGesture"));
        if (entry.IsNavigableDirectory)
        {
            var direction = new MenuItem { Header = I18n.T("panel.menu.chooseDirection") }; menu.Items.Add(direction);
            foreach (var value in Enum.GetValues<ExpandDirection>())
            {
                var choice = new MenuItem { Header = BrowserController.DirectionName(value) };
                choice.Click += (_, _) => _controller.OpenChild(this, entry.NavigablePath, Bounds(item), value, true, entry.FullPath); direction.Items.Add(choice);
            }
        }
        menu.Items.Add(new Separator());
        Add(I18n.T("panel.menu.copy"), () => Copy(false), "Ctrl+C"); Add(I18n.T("panel.menu.cut"), () => Copy(true), "Ctrl+X");
        Add(I18n.T("panel.menu.paste"), () => _ = PasteAsync(entry.IsNavigableDirectory ? entry.NavigablePath : State.Path), "Ctrl+V");
        Add(I18n.T("panel.menu.rename"), () => StartInlineRename(entry), "F2");
        Add(I18n.T("panel.menu.recycle"), () => _ = DeleteAsync(), "Delete");
        AddUndo(menu);
        menu.Items.Add(new Separator());
        Add(I18n.T("panel.menu.copyPath"), () => Clipboard.SetText(entry.FullPath));
        Add(I18n.T("panel.menu.showInExplorer"), () => _controller.ShowInExplorer(entry.FullPath, true));
        if (entry.IsFolderShortcut)
            Add(I18n.T("panel.menu.openTargetInExplorer"), () => _controller.ShowInExplorer(entry.ShortcutTarget!, false));
        Add(I18n.T("panel.menu.moreSystem"), () => _controller.SystemMenu(this, SelectedPaths(), verb =>
        {
            Action? action = verb switch
            {
                "copy" => () => Copy(false), "cut" => () => Copy(true), "delete" => () => _ = DeleteAsync(),
                "paste" => () => _ = PasteAsync(entry.IsNavigableDirectory ? entry.NavigablePath : State.Path),
                "rename" => () => StartInlineRename(entry),
                "open" => OpenItem,
                _ => null
            };
            if (action == null) return false;
            Dispatcher.BeginInvoke(action); return true;
        }));
        TrackMenu(menu);
        return menu;
    }

    private ContextMenu EnsureBackgroundMenu()
    {
        var menu = _backgroundMenu ??= new ContextMenu();
        if (_backgroundMenuBuilt) return menu;
        _backgroundMenuBuilt = true;
        PanelStyles.ApplyContextMenuTheme(menu);
        void Add(string label, Action action, string? gesture = null)
        {
            var item = new MenuItem { Header = label, InputGestureText = gesture ?? "" };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        Add(I18n.T("panel.menu.newFolder"), () => _ = NewFolderAsync(), "Ctrl+Shift+N"); Add(I18n.T("panel.menu.paste"), () => _ = PasteAsync(State.Path), "Ctrl+V");
        AddUndo(menu);
        Add(I18n.T("panel.menu.openFolderInExplorer"), () => _controller.ShowInExplorer(State.Path, false));
        if (Level > 0) Add(I18n.T("panel.menu.collapseLayer"), () => _controller.CollapseFrom(this, false));
        menu.Items.Add(new Separator());
        var redirect = new MenuItem { Header = I18n.T("panel.menu.redirectLayer") }; menu.Items.Add(redirect);
        foreach (var value in Enum.GetValues<ExpandDirection>())
        {
            var choice = new MenuItem { Header = BrowserController.DirectionName(value) };
            choice.Click += (_, _) => _controller.RedirectPanel(this, value);
            redirect.Items.Add(choice);
        }
        var sort = new MenuItem { Header = I18n.T("panel.menu.sortBy") }; menu.Items.Add(sort);
        foreach (var (key, label) in new[] { ("Manual", I18n.T("panel.menu.sortManual")), ("Name", I18n.T("panel.menu.sortName")), ("Modified", I18n.T("panel.menu.sortModified")), ("Type", I18n.T("panel.menu.sortType")), ("Size", I18n.T("panel.menu.sortSize")) })
        {
            var choice = new MenuItem { Header = label, IsCheckable = true, IsChecked = _preferences.SortBy == key, Tag = key };
            choice.Click += (_, _) => _controller.ChangeFolderSort(this, sortBy: key); sort.Items.Add(choice);
        }
        var reverse = new MenuItem { Header = I18n.T("panel.menu.sortDescending"), IsCheckable = true, IsChecked = _preferences.SortDescending };
        reverse.Click += (_, _) => _controller.ChangeFolderSort(this, descending: reverse.IsChecked); sort.Items.Add(reverse);
        menu.Opened += (_, _) => { bool manual = _preferences.ManualOrders.ContainsKey(ManualOrder.Key(State.Path)); foreach (var item in sort.Items.OfType<MenuItem>()) if (item.Tag is string key) item.IsChecked = manual ? key == "Manual" : _preferences.SortBy == key; reverse.IsChecked = !manual && _preferences.SortDescending; reverse.IsEnabled = !manual; };
        TrackMenu(menu); return menu;
    }
    private void AddUndo(ContextMenu menu)
    {
        var undo = new MenuItem { Header = I18n.T("panel.menu.undo"), InputGestureText = "Ctrl+Z" };
        undo.Click += (_, _) => _ = _controller.UndoAsync(this);
        menu.Opened += (_, _) => undo.IsEnabled = _controller.CanUndo;
        menu.Items.Add(undo);
    }
    private void TrackMenu(ContextMenu menu) { menu.Opened += (_, _) => _controller.MenuOpened(menu); menu.Closed += (_, _) => _controller.MenuClosed(menu); }

    private async void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (IsInlineRenaming) return;
        if (_controller.Checking || _controller.Busy || _controller.Dragging || _controller.GestureArmed) return;

        // Track Chinese TSF IME letter-entry so Space-to-commit or Backspace-on-Pinyin never triggers preview or collapse.
        if (args.Key == Key.ImeProcessed)
        {
            Key imeKey = args.ImeProcessedKey;
            if ((imeKey >= Key.A && imeKey <= Key.Z) || (imeKey >= Key.D0 && imeKey <= Key.D9))
            {
                _imePendingKeys++;
                _imeSessionActive = true;
                _lastImeActivityAt = Environment.TickCount64;
                return;
            }
            if (imeKey == Key.Back && (_imeSessionActive || _imeComposing || _imePendingKeys > 0))
            {
                _imePendingKeys = Math.Max(0, _imePendingKeys - 1);
                if (_imePendingKeys == 0 && !_imeComposing) _imeSessionActive = false;
                _lastImeActivityAt = Environment.TickCount64;
                return;
            }
            if (imeKey is Key.Space or Key.Return && (_imeSessionActive || _imeComposing || _imePendingKeys > 0))
            {
                _imePendingKeys = 0;
                _imeSessionActive = false;
                _lastImeActivityAt = Environment.TickCount64;
                return;
            }
            if (imeKey == Key.Escape)
            {
                _imePendingKeys = 0;
                _imeComposing = false;
                _imeSessionActive = false;
                _lastImeActivityAt = Environment.TickCount64;
                return;
            }
            if (IsImeBusy)
            {
                _lastImeActivityAt = Environment.TickCount64;
                return;
            }
        }
        else if (IsImeBusy)
        {
            return;
        }

        // Strict boundary: while the search bar is open or focused, Space and Backspace belong exclusively to the search box.
        if (_filterOpen || ReferenceEquals(Keyboard.FocusedElement, _filterBox) || Keyboard.FocusedElement is TextBoxBase)
        {
            if (args.Key == Key.Escape && _filterOpen)
            {
                args.Handled = true;
                ClearFilter();
            }
            return;
        }

        Key key = args.Key == Key.System ? args.SystemKey
            : args.Key == Key.ImeProcessed ? args.ImeProcessedKey
            : args.Key;
        ModifierKeys modifiers = Keyboard.Modifiers;

        // Alt + Arrow keys redirect this panel immediately without touching files.
        if (modifiers == ModifierKeys.Alt)
        {
            ExpandDirection? redirect = key switch
            {
                Key.Right => ExpandDirection.Right,
                Key.Left => ExpandDirection.Left,
                Key.Up => ExpandDirection.Up,
                Key.Down => ExpandDirection.Down,
                _ => null
            };
            if (redirect != null)
            {
                args.Handled = true;
                _controller.RedirectPanel(this, redirect.Value);
                return;
            }
        }

        bool control = modifiers.HasFlag(ModifierKeys.Control);
        if (control)
        {
            switch (key)
            {
                case Key.A: _list.SelectAll(); args.Handled = true; return;
                case Key.C: Copy(false); args.Handled = true; return;
                case Key.X: Copy(true); args.Handled = true; return;
                case Key.V: args.Handled = true; await PasteAsync(State.Path); return;
                case Key.Z: args.Handled = true; await _controller.UndoAsync(this); return;
                case Key.P: _controller.TogglePin(); args.Handled = true; return;
                case Key.N when modifiers.HasFlag(ModifierKeys.Shift): args.Handled = true; await NewFolderAsync(); return;
            }
        }

        if (modifiers == ModifierKeys.None)
        {
            if (key == Key.Space)
            {
                if (_controller.IsPreviewOpen)
                {
                    _controller.ClosePreview();
                    args.Handled = true;
                    return;
                }
                if (!_filterOpen && _controller.TogglePreviewFor(this))
                {
                    args.Handled = true;
                    return;
                }
                return;
            }
            if (key == Key.Back)
            {
                args.Handled = true;
                if (_filterOpen) BackspaceFilter();
                else _controller.CollapseDeepest(true);
                return;
            }
            if (key == Key.Left && !_preferences.Grid && !_filterOpen)
            {
                args.Handled = true;
                _controller.CollapseFrom(this, true);
                return;
            }
            if (key == Key.Right && !_preferences.Grid && _list.SelectedItems.Count == 1 && _list.SelectedItem is FileEntry rightEntry && rightEntry.IsNavigableDirectory)
            {
                args.Handled = true;
                _list.ScrollIntoView(rightEntry); _list.UpdateLayout();
                if (_list.ItemContainerGenerator.ContainerFromItem(rightEntry) is ListBoxItem rightItem)
                    await _controller.OpenChildFromKeyboardAsync(this, rightEntry.NavigablePath, Bounds(rightItem), rightEntry.FullPath);
                return;
            }
        }

        if (key == Key.Delete) { args.Handled = true; await DeleteAsync(); return; }
        if (key == Key.F2 && _list.SelectedItems.Count == 1 && _list.SelectedItem is FileEntry rename)
        {
            args.Handled = true;
            StartInlineRename(rename);
            return;
        }
        if (key == Key.Enter && _list.SelectedItem is FileEntry entry)
        {
            args.Handled = true;
            await OpenEntryByKeyboardAsync(entry);
        }
    }

    private async Task OpenEntryByKeyboardAsync(FileEntry entry)
    {
        if (entry.IsNavigableDirectory)
        {
            _list.ScrollIntoView(entry); _list.UpdateLayout();
            if (_list.ItemContainerGenerator.ContainerFromItem(entry) is ListBoxItem item)
                await _controller.OpenChildFromKeyboardAsync(this, entry.NavigablePath, Bounds(item), entry.FullPath);
        }
        else if (entry.ShortcutError != null)
        {
            _list.ScrollIntoView(entry); _list.UpdateLayout();
            var anchor = _list.ItemContainerGenerator.ContainerFromItem(entry) is ListBoxItem item ? Bounds(item).Center : CardBounds.Center;
            _controller.ShowItemTip(entry.ShortcutError, anchor);
        }
        else _controller.OpenFile(entry.FullPath);
    }

    private void MoveFilterSelection(int delta)
    {
        if (_list.Items.Count == 0) return;
        int current = _list.SelectedIndex;
        int next = current < 0 ? (delta > 0 ? 0 : _list.Items.Count - 1) : Math.Clamp(current + delta, 0, _list.Items.Count - 1);
        _list.SelectedItems.Clear();
        _list.SelectedIndex = next;
        _list.ScrollIntoView(_list.SelectedItem);
    }

    private void OnPreviewTextInputStart(object sender, TextCompositionEventArgs args)
    {
        if (IsInlineRenaming || _controller.Checking || _controller.Busy || _controller.Dragging || _controller.GestureArmed) return;
        _imeComposing = true;
        _imeSessionActive = true;
        _lastImeActivityAt = Environment.TickCount64;
    }

    private void OnPreviewTextInputUpdate(object sender, TextCompositionEventArgs args)
    {
        if (IsInlineRenaming) return;
        _imeComposing = !string.IsNullOrEmpty(args.TextComposition?.CompositionText);
        if (_imeComposing) _imeSessionActive = true;
        _lastImeActivityAt = Environment.TickCount64;
    }

    private void OnPreviewTextInput(object sender, TextCompositionEventArgs args)
    {
        _imePendingKeys = 0;
        _imeComposing = false;
        _imeSessionActive = false;
        _lastImeActivityAt = Environment.TickCount64;

        if (IsInlineRenaming || _controller.Checking || _controller.Busy || _controller.Dragging || _controller.GestureArmed) return;
        // If focus is already inside the genuine filter TextBox, let it handle native input directly.
        if (ReferenceEquals(Keyboard.FocusedElement, _filterBox) || _filterBox.IsKeyboardFocusWithin) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) || Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) return;
        string text = args.Text;
        if (string.IsNullOrEmpty(text)) return;
        if (text.All(char.IsControl)) return;
        if (!_filterOpen && string.IsNullOrWhiteSpace(text)) return;
        AppendFilterText(text);
        if (!_controller.Checking)
        {
            _filterBox.Focus();
            _filterBox.CaretIndex = _filterBox.Text.Length;
        }
        args.Handled = true;
    }

    internal void AppendFilterText(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        _filterOpen = true;
        _filterQuery += text;
        ApplyCurrentFilter(selectFirst: true);
    }

    internal void BackspaceFilter()
    {
        if (!_filterOpen) return;
        if (_filterQuery.Length == 0) return; // Strict boundary: keep filter bar open instead of collapsing panel levels.
        _filterQuery = _filterQuery[..^1];
        ApplyCurrentFilter(selectFirst: _filterQuery.Length > 0);
    }

    internal void ClearFilter()
    {
        if (!_filterOpen && _filterQuery.Length == 0) return;
        _filterOpen = false;
        _filterQuery = "";
        _imePendingKeys = 0;
        _imeComposing = false;
        _imeSessionActive = false;
        ApplyCurrentFilter(selectFirst: false);
        if (!_controller.Checking && !_closed && !_retiring && IsVisible)
            FocusWithoutChangingSelection(null, preserveScroll: true);
    }

    private void ApplyCurrentFilter(bool selectFirst)
    {
        List<FileEntry> visible = _filterQuery.Length == 0
            ? _allEntries
            : _allEntries.Where(entry => EntryFilter.Matches(entry.Name, _filterQuery, ChineseInitials.Resolve)).ToList();

        _syncingFilterBox = true;
        try
        {
            if (_filterBox.Text != _filterQuery)
            {
                _filterBox.Text = _filterQuery;
                _filterBox.CaretIndex = _filterQuery.Length;
            }
        }
        finally { _syncingFilterBox = false; }

        _filterPlaceholder.Visibility = _filterOpen && _filterQuery.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _filterCount.Text = _filterQuery.Length == 0 ? I18n.F("panel.filterCount.all", _allEntries.Count) : visible.Count == 0 ? I18n.T("panel.filterCount.none") : $"{visible.Count}/{_allEntries.Count}";
        _filterBar.Visibility = _filterOpen ? Visibility.Visible : Visibility.Collapsed;

        string[] previousSelection = State.SelectedPaths;
        _applyingEntries = true;
        try
        {
            _list.ItemsSource = visible;
            if (selectFirst && visible.Count > 0)
            {
                _list.SelectedItems.Clear();
                _list.SelectedItem = visible[0];
            }
            else if (_filterQuery.Length == 0 && previousSelection.Length > 0)
            {
                _list.SelectedItems.Clear();
                foreach (var entry in visible.Where(entry => previousSelection.Contains(entry.FullPath, StringComparer.OrdinalIgnoreCase)))
                    _list.SelectedItems.Add(entry);
            }
        }
        finally { _applyingEntries = false; }
        UpdateEmptyState(visible.Count);
        UpdateCount();
        UpdateBranchHighlight();
    }

    private void UpdateEmptyState(int visibleCount)
    {
        if (visibleCount > 0)
        {
            _emptyHint.Visibility = Visibility.Collapsed;
            return;
        }
        _emptyHint.Text = HasFilter ? I18n.T("panel.noMatches") : I18n.T("panel.emptyFolder");
        _emptyHint.Visibility = Visibility.Visible;
    }

    internal FileEntry? EntryAtCursor(ScreenPoint? screenPoint = null)
    {
        if (_closed || _retiring || !IsVisible) return null;
        if (PresentationSource.FromVisual(_list) == null) return null;
        var cursor = screenPoint ?? Native.Cursor();
        Point pos;
        try { pos = _list.PointFromScreen(new Point(cursor.X, cursor.Y)); }
        catch (InvalidOperationException) { return null; }
        if (pos.X < 0 || pos.Y < 0 || pos.X > _list.ActualWidth || pos.Y > _list.ActualHeight) return null;
        var hit = _list.InputHitTest(pos) as DependencyObject;
        return hit != null && ItemsControl.ContainerFromElement(_list, hit) is ListBoxItem { DataContext: FileEntry entry } ? entry : null;
    }

    internal bool StartInlineRename(string path)
    {
        var entry = _list.Items.OfType<FileEntry>().FirstOrDefault(item => FileOperations.Same(item.FullPath, path));
        return entry != null && StartInlineRename(entry);
    }

    internal bool StartInlineRename(FileEntry entry)
    {
        if (_closed || _retiring || _controller.Busy || _controller.GestureArmed || IsInlineRenaming) return false;
        _list.SelectedItems.Clear();
        _list.SelectedItem = entry;
        _list.ScrollIntoView(entry);
        _list.UpdateLayout();
        if (_list.ItemContainerGenerator.ContainerFromItem(entry) is not ListBoxItem item) return false;

        var nameText = VisualDescendants(item).OfType<TextBlock>().FirstOrDefault(tb => tb.Name == "PART_EntryName");
        Rect itemRect = item.TransformToAncestor(_card).TransformBounds(new Rect(item.RenderSize));
        Rect boxRect;
        if (_preferences.Grid)
        {
            double width = Math.Min(Math.Max(148, itemRect.Width + 40), Math.Max(80, _card.ActualWidth - 16));
            double x = Math.Clamp(itemRect.Left + (itemRect.Width - width) / 2, 8, Math.Max(8, _card.ActualWidth - width - 8));
            double y = nameText != null ? nameText.TransformToAncestor(_card).TransformBounds(new Rect(nameText.RenderSize)).Top - 3 : itemRect.Bottom - 26;
            boxRect = new Rect(x, Math.Clamp(y, HeaderHeight + 4, Math.Max(HeaderHeight + 4, _card.ActualHeight - 30)), width, 26);
        }
        else
        {
            double left = nameText != null ? nameText.TransformToAncestor(_card).TransformBounds(new Rect(nameText.RenderSize)).Left - 5 : itemRect.Left + 28;
            double width = Math.Max(80, _card.ActualWidth - left - 18);
            boxRect = new Rect(left, itemRect.Top + 1, width, Math.Max(26, itemRect.Height - 2));
        }

        _inlineEntry = entry;
        _controller.BeginInlineEdit();
        _inlineLayer.Children.Clear();

        var stack = new StackPanel { Width = boxRect.Width };
        var box = new TextBox
        {
            Text = entry.Name,
            Height = boxRect.Height,
            FontFamily = FontFamily,
            FontSize = _preferences.Grid ? 11.5 : 12,
            Padding = new Thickness(5, 2, 5, 2),
            VerticalContentAlignment = VerticalAlignment.Center,
            Background = Palette.Background,
            Foreground = Palette.Foreground,
            CaretBrush = Palette.Foreground,
            BorderBrush = Palette.Accent,
            BorderThickness = new Thickness(1.5)
        };
        System.Windows.Automation.AutomationProperties.SetName(box, I18n.T("panel.menu.rename"));
        var error = new TextBlock
        {
            Foreground = Palette.Error,
            Background = Palette.Header,
            FontSize = 10.5,
            Padding = new Thickness(6, 3, 6, 3),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed
        };
        var errorFrame = new Border
        {
            Child = error,
            Background = Palette.Header,
            BorderBrush = Palette.Error,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 2, 0, 0),
            Visibility = Visibility.Collapsed
        };

        box.TextChanged += (_, _) =>
        {
            error.Text = "";
            error.Visibility = Visibility.Collapsed;
            errorFrame.Visibility = Visibility.Collapsed;
        };
        box.PreviewKeyDown += async (_, keyArgs) =>
        {
            if (keyArgs.Key == Key.Enter)
            {
                keyArgs.Handled = true;
                await CommitInlineRenameAsync();
            }
            else if (keyArgs.Key == Key.Escape)
            {
                keyArgs.Handled = true;
                CancelInlineRename();
            }
        };
        box.LostKeyboardFocus += async (_, _) =>
        {
            if (_inlineClosing || _inlineEntry == null || _controller.Checking) return;
            string current = box.Text;
            if (current != entry.Name && NameDialog.ValidateFileName(current) == null)
                await CommitInlineRenameAsync();
            else
                CancelInlineRename();
        };

        stack.Children.Add(box);
        stack.Children.Add(errorFrame);
        Canvas.SetLeft(stack, boxRect.X);
        Canvas.SetTop(stack, boxRect.Y);
        _inlineLayer.Children.Add(stack);
        _inlineLayer.Visibility = Visibility.Visible;
        _inlineBox = box;
        _inlineError = error;

        if (!_controller.Checking) Activate();
        box.Focus();
        int dot = entry.Name.LastIndexOf('.');
        box.Select(0, !entry.IsDirectory && dot > 0 ? dot : entry.Name.Length);
        Keyboard.Focus(box);
        return true;
    }

    internal void SetInlineRenameText(string value)
    {
        if (_inlineBox != null) _inlineBox.Text = value;
    }

    internal async Task<bool> CommitInlineRenameAsync()
    {
        if (_inlineEntry is not { } entry || _inlineBox is not { } box || _inlineClosing) return false;
        string value = box.Text;
        if (value == entry.Name) { CancelInlineRename(); return true; }
        if (NameDialog.ValidateFileName(value) is { } message)
        {
            if (_inlineError != null)
            {
                _inlineError.Text = message;
                _inlineError.Visibility = Visibility.Visible;
                if (_inlineError.Parent is Border frame) frame.Visibility = Visibility.Visible;
            }
            box.Focus();
            return false;
        }

        string sourcePath = entry.FullPath;
        CloseInlineOverlay(restoreFocus: false);
        bool ok = await _controller.OperateAsync([new(FileAction.Rename, sourcePath, Name: value)], this);
        FocusEntryForKeyboard(Path.Combine(State.Path, value));
        return ok;
    }

    internal void CancelInlineRename()
    {
        if (_inlineEntry == null) return;
        string restorePath = _inlineEntry.FullPath;
        CloseInlineOverlay(restoreFocus: true, restorePath);
    }

    private void CloseInlineOverlay(bool restoreFocus, string? entryPath = null)
    {
        _inlineClosing = true;
        try
        {
            _inlineEntry = null;
            _inlineBox = null;
            _inlineError = null;
            _inlineLayer.Children.Clear();
            _inlineLayer.Visibility = Visibility.Collapsed;
            _controller.EndInlineEdit();
            if (restoreFocus && !_closed && !_retiring && IsVisible)
                FocusEntryForKeyboard(entryPath);
        }
        finally { _inlineClosing = false; }
    }

    private string[] SelectedPaths() => _list.SelectedItems.OfType<FileEntry>().Select(entry => entry.FullPath).ToArray();
    private void Copy(bool cut)
    {
        var paths = SelectedPaths(); if (paths.Length == 0) return;
        var files = new StringCollection(); files.AddRange(paths);
        var data = new DataObject(); data.SetFileDropList(files);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(cut ? 2 : 1)));
        try { Clipboard.SetDataObject(data, true); }
        catch (System.Runtime.InteropServices.COMException error) { Paths.Log("Clipboard: " + error.Message); }
    }
    private async Task PasteAsync(string target)
    {
        try
        {
            var clipboard = Clipboard.GetDataObject();
            if (clipboard == null || !clipboard.GetDataPresent(DataFormats.FileDrop)) return;
            var action = TransferFormats.PasteAction(clipboard.GetData("Preferred DropEffect"));
            var paths = TransferFormats.FilePaths(clipboard.GetData(DataFormats.FileDrop)).Where(FileOperations.Exists).ToArray();
            TransferFormats.PrepareManagedTransfer(clipboard);
            if (await _controller.OperateAsync(paths.Select(path => new ShellRequest(action, path, target)).ToArray(), this)) TransferFormats.CompleteManagedTransfer(clipboard, action, true);
        }
        catch (System.Runtime.InteropServices.COMException error) { Paths.Log("Paste: " + error.Message); }
    }
    private Task DeleteAsync() => _controller.OperateAsync(SelectedPaths().Select(path => new ShellRequest(FileAction.Recycle, path)).ToArray(), this);
    private Task NewFolderAsync()
    {
        string suggestion = I18n.T("panel.newFolderDefault");
        for (int index = 2; FileOperations.Exists(Path.Combine(State.Path, suggestion)); index++) suggestion = I18n.F("panel.newFolderIndexed", index);
        string? name = _controller.AskName(this, I18n.T("panel.menu.newFolder"), suggestion);
        return name == null || _closed ? Task.CompletedTask : _controller.OperateAsync([new(FileAction.NewFolder, State.Path, Name: name)], this);
    }

    private void OnDragOver(object sender, DragEventArgs args)
    {
        bool copy = args.KeyStates.HasFlag(DragDropKeyStates.ControlKey);
        var preferred = copy ? DragDropEffects.Copy : DragDropEffects.Move;
        _dropPaths ??= TransferFormats.DropPaths(args.Data);
        Point listPoint = args.GetPosition(_list);
        AutoScrollDuringDrag(listPoint);
        var position = ResolveDrop(listPoint, _dropPaths);
        string target = position.Target;
        _dropAllowed = TransferFormats.CanDrop(_dropPaths, target, copy, position.Placement != null) && AccessPolicy.Allows(target) && Directory.Exists(target) && (!_preferences.TestOnly || _dropPaths.All(path => FileOperations.IsInside(path, Paths.DemoRoot)));
        args.Effects = !_controller.Busy && _dropAllowed && args.AllowedEffects.HasFlag(preferred) ? preferred : DragDropEffects.None;
        bool valid = args.Effects != DragDropEffects.None;
        SetDropFeedback(valid ? position.Folder : null, valid && position.Placement == null);
        ShowInsertion(valid ? position.Start : null, position.End);
        UpdateSpringLoadedFolder(valid ? position.Folder : null);
        args.Handled = true;
    }

    private void AutoScrollDuringDrag(Point listPoint)
    {
        long now = Environment.TickCount64;
        if (now - _lastAutoScrollAt < 65) return;
        var scroll = FindScroll();
        if (scroll == null || scroll.ScrollableHeight <= 0) return;
        const double edge = 28;
        double step = _preferences.Grid ? 28 : 1;
        if (listPoint.Y >= 0 && listPoint.Y < edge && scroll.VerticalOffset > 0)
        {
            scroll.ScrollToVerticalOffset(Math.Max(0, scroll.VerticalOffset - step));
            _lastAutoScrollAt = now;
        }
        else if (listPoint.Y > _list.ActualHeight - edge && listPoint.Y <= _list.ActualHeight && scroll.VerticalOffset < scroll.ScrollableHeight)
        {
            scroll.ScrollToVerticalOffset(Math.Min(scroll.ScrollableHeight, scroll.VerticalOffset + step));
            _lastAutoScrollAt = now;
        }
    }

    private void UpdateSpringLoadedFolder(ListBoxItem? folderItem)
    {
        if (folderItem?.DataContext is not FileEntry entry || !entry.IsNavigableDirectory || !AccessPolicy.Allows(entry.NavigablePath))
        {
            _springFolderPath = null;
            return;
        }
        if (_dropPaths != null && _dropPaths.Any(path => FileOperations.IsInside(entry.NavigablePath, path)))
        {
            _springFolderPath = null;
            return;
        }
        long now = Environment.TickCount64;
        if (!FileOperations.Same(_springFolderPath, entry.NavigablePath))
        {
            _springFolderPath = entry.NavigablePath;
            _springSince = now;
            return;
        }
        if (now - _springSince >= 550)
        {
            _springSince = long.MaxValue;
            _controller.OpenChildForDrag(this, entry.NavigablePath, Bounds(folderItem), entry.FullPath);
        }
    }

    private DropPosition ResolveDrop(Point point, string[] paths)
    {
        var entries = _list.Items.OfType<FileEntry>().ToArray();
        var hit = _list.InputHitTest(point) as DependencyObject;
        var item = hit == null ? null : ItemsControl.ContainerFromElement(_list, hit) as ListBoxItem;
        int index = entries.Length;
        if (item?.DataContext is FileEntry entry)
        {
            var local = _list.TranslatePoint(point, item);
            bool center = _preferences.Grid ? local.X > item.ActualWidth * .25 && local.X < item.ActualWidth * .75 && local.Y > item.ActualHeight * .2 && local.Y < item.ActualHeight * .8 : local.Y > item.ActualHeight * .25 && local.Y < item.ActualHeight * .75;
            if (entry.IsNavigableDirectory && center) return new(entry.NavigablePath, null, item, null, default);
            index = Array.IndexOf(entries, entry) + (_preferences.Grid ? local.X >= item.ActualWidth / 2 ? 1 : 0 : local.Y >= item.ActualHeight / 2 ? 1 : 0);
        }
        else if (point.Y < 0) index = 0;
        if (_preferences.ManualFoldersFirst && paths.Length > 0)
        {
            int folders = entries.Count(entry => entry.IsDirectory);
            if (paths.All(Directory.Exists)) index = Math.Min(index, folders);
            else if (paths.All(path => !Directory.Exists(path))) index = Math.Max(index, folders);
        }
        ListBoxItem? boundary = index < entries.Length ? _list.ItemContainerGenerator.ContainerFromIndex(index) as ListBoxItem : entries.Length > 0 ? _list.ItemContainerGenerator.ContainerFromIndex(entries.Length - 1) as ListBoxItem : null;
        Point start, end;
        if (boundary != null)
        {
            var rect = boundary.TransformToAncestor(_list).TransformBounds(new Rect(boundary.RenderSize));
            if (_preferences.Grid) { double x = index == entries.Length ? rect.Right : rect.Left; start = new(x, rect.Top + 3); end = new(x, rect.Bottom - 3); }
            else { double y = index == entries.Length ? rect.Bottom : rect.Top; start = new(8, y); end = new(Math.Max(8, _list.ActualWidth - 22), y); }
        }
        else { double y = index == 0 ? 8 : Math.Max(8, _list.ActualHeight - 8); start = new(8, y); end = new(Math.Max(8, _list.ActualWidth - 22), y); }
        if (HasFilter)
            return new(State.Path, null, null, null, default);
        start = new(Math.Clamp(start.X, 6, Math.Max(6, _list.ActualWidth - 6)), Math.Clamp(start.Y, 6, Math.Max(6, _list.ActualHeight - 6)));
        end = new(Math.Clamp(end.X, 6, Math.Max(6, _list.ActualWidth - 6)), Math.Clamp(end.Y, 6, Math.Max(6, _list.ActualHeight - 6)));
        return new(State.Path, new(State.Path, entries.Select(entry => entry.Name).ToArray(), index), null, start, end);
    }
    private void ShowInsertion(Point? start, Point end)
    {
        if (_insertion == null && AdornerLayer.GetAdornerLayer(_list) is { } layer) { _insertion = new(_list) { IsHitTestVisible = false }; layer.Add(_insertion); }
        if (_insertion != null) { _insertion.Start = start; _insertion.End = end; _insertion.InvalidateVisual(); }
    }
    private void SetDropFeedback(ListBoxItem? target, bool valid)
    {
        if (!ReferenceEquals(_dropTarget, target))
        {
            if (_dropTarget != null) BranchVisual.SetIsDropTarget(_dropTarget, false);
            _dropTarget = target;
            if (_dropTarget != null) BranchVisual.SetIsDropTarget(_dropTarget, true);
        }
        _card.BorderBrush = valid && target == null ? Palette.Accent : (_elevated ? Palette.ActiveBorder : Palette.Border);
    }
    private void ClearDropFeedback()
    {
        SetDropFeedback(null, false); ShowInsertion(null, default); _dropPaths = null; _springFolderPath = null;
    }
    private async void OnDragMove(object sender, MouseEventArgs args)
    {
        if (IsInlineRenaming) return;
        if (args.LeftButton != MouseButtonState.Pressed) { _dragStart = null; _dragPaths = null; RefreshHoverAtCursor(); return; }
        if (_controller.GestureArmed) { args.Handled = true; return; }
        if (_controller.Busy || _controller.Checking || _dragStart is not Point start) return;
        Point current = args.GetPosition(_list);
        if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStart = null; _pendingDeselect = null; _controller.CancelNormalHold();
        string[] paths = _dragPaths ?? SelectedPaths(); _dragPaths = null;
        if (paths.Length == 0) return;
        if (Program.UiCheck) Paths.Log("Drag payload: " + string.Join(" | ", paths));
        // A fast pointer can cross another row before the first move message is handled.
        // Restore the original selection so the highlight agrees with the immutable payload.
        var selection = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        _list.SelectedItems.Clear();
        foreach (var entry in _list.Items.OfType<FileEntry>().Where(entry => selection.Contains(entry.FullPath))) _list.SelectedItems.Add(entry);
        args.Handled = true;
        var files = new StringCollection(); files.AddRange(paths); var data = new DataObject(); data.SetFileDropList(files);
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(2)));
        _desktopDrop = null; _inDragDrop = true; _controller.BeginDrag(); DragDropEffects result = DragDropEffects.None;
        try { result = DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy | DragDropEffects.Move); }
        catch (Exception error) { Paths.Log("Drag out: " + error); }
        finally { _inDragDrop = false; _controller.EndDrag(); }
        if (_desktopDrop is { } drop) await _controller.OperateAsync(paths.Select(path => new ShellRequest(drop.Copy ? FileAction.Copy : FileAction.Move, path, drop.Target)).ToArray(), this);
        else if (!_controller.OwnDropReceived && TransferFormats.CompletedExternalDrop(data, result)) _controller.HideForExternalActivity();
    }
    private void RefreshHoverAtCursor()
    {
        if (_closed || _retiring || !IsVisible || IsInlineRenaming || Native.PrimaryButtonDown || Native.SecondaryButtonDown) return;
        if (_list.SelectedItems.Count >= 2 || Native.ControlDown || Native.ShiftDown) { _controller.CancelCandidate(this); return; }
        if (PresentationSource.FromVisual(_list) == null) return;
        var cursor = Native.Cursor();
        Point pos;
        try { pos = _list.PointFromScreen(new Point(cursor.X, cursor.Y)); }
        catch (InvalidOperationException) { return; }
        if (pos.X < 0 || pos.Y < 0 || pos.X > _list.ActualWidth || pos.Y > _list.ActualHeight) { _controller.CancelCandidate(this); return; }
        var hit = _list.InputHitTest(pos) as DependencyObject;
        if (hit != null && ItemsControl.ContainerFromElement(_list, hit) is ListBoxItem { DataContext: FileEntry entry } item && entry.IsNavigableDirectory && !IsFolderClickSuppressed(entry.FullPath) && AccessPolicy.Allows(entry.NavigablePath))
            _controller.Candidate(this, entry, Bounds(item));
        else _controller.CancelCandidate(this);
    }
    private void OnQueryContinueDrag(object sender, QueryContinueDragEventArgs args)
    {
        if (args.Action == DragAction.Cancel || args.EscapePressed || args.KeyStates.HasFlag(DragDropKeyStates.LeftMouseButton)) return;
        var point = Native.Cursor();
        if (!Native.IsDesktop(point)) return;
        string? target = DesktopResolver.DropTarget(point);
        if (target == null) return;
        args.Action = DragAction.Cancel; args.Handled = true;
        if (AccessPolicy.Allows(target) && Directory.Exists(target)) _desktopDrop = (target, args.KeyStates.HasFlag(DragDropKeyStates.ControlKey));
        else _controller.DragBlocked();
    }
    private async void OnDrop(object sender, DragEventArgs args)
    {
        var data = args.Data; string[] paths = TransferFormats.DropPaths(data);
        args.Handled = true;
        var position = ResolveDrop(args.GetPosition(_list), paths);
        string target = position.Target;
        bool copy = args.KeyStates.HasFlag(DragDropKeyStates.ControlKey);
        ClearDropFeedback();
        if (!TransferFormats.CanDrop(paths, target, copy, position.Placement != null) || !AccessPolicy.Allows(target) || !Directory.Exists(target) || (_preferences.TestOnly && paths.Any(path => !FileOperations.IsInside(path, Paths.DemoRoot)))) { args.Effects = DragDropEffects.None; _controller.DragBlocked(); return; }
        _controller.MarkOwnDrop(); _controller.CancelNormalHold();
        var action = copy ? FileAction.Copy : FileAction.Move;
        // Native Shell optimized moves are owned by the target. Never ask the source to delete on Drop return.
        args.Effects = copy ? DragDropEffects.Copy : DragDropEffects.None;
        TransferFormats.PrepareManagedTransfer(data);
        if (await _controller.OperateAsync(paths.Select(path => new ShellRequest(action, path, target)).ToArray(), this, position.Placement)) TransferFormats.CompleteManagedTransfer(data, action);
    }
    internal static List<FileEntry> EnumerateEntries(string folderPath, Preferences preferences, CancellationToken token, bool checkMode)
    {
        var comparer = new FileEntryComparer(preferences, folderPath);
        return Directory.EnumerateFileSystemEntries(folderPath, "*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, RecurseSubdirectories = false })
            .Select(path =>
            {
                token.ThrowIfCancellationRequested();
                if (checkMode && CheckReadDelayMilliseconds > 0 && token.WaitHandle.WaitOne(CheckReadDelayMilliseconds)) token.ThrowIfCancellationRequested();
                try
                {
                    var attributes = File.GetAttributes(path);
                    uint rawAttributes = (uint)attributes;
                    bool directory = (attributes & FileAttributes.Directory) != 0;
                    bool isCloudPlaceholder = false;
                    if ((attributes & FileAttributes.ReparsePoint) != 0 && AccessPolicy.TryReadMetadata(path, out var metadata))
                    {
                        rawAttributes = metadata.Attributes;
                        directory = metadata.IsDirectory;
                        isCloudPlaceholder = metadata.IsCloudPlaceholder;
                    }
                    else
                    {
                        isCloudPlaceholder = CloudPolicy.IsCloudPlaceholderAttributes(rawAttributes, directory);
                    }
                    string? shortcutTarget = null, shortcutError = null;
                    if (!directory && !isCloudPlaceholder && path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
                    {
                        var resolved = DesktopResolver.ResolveShortcut(path);
                        if (resolved != null)
                        {
                            if (resolved.Error == null) shortcutTarget = resolved.Path;
                            else shortcutError = resolved.Error;
                        }
                    }
                    FileSystemInfo info = directory ? new DirectoryInfo(path) : new FileInfo(path);
                    bool needsExact = ShellIcons.NeedsExactIcon(path, directory, rawAttributes, isCloudPlaceholder);
                    var icon = ShellIcons.For(path, directory, shortcutTarget != null);
                    return new FileEntry(path, Path.GetFileName(path), directory, icon, info.LastWriteTimeUtc, info is FileInfo file ? file.Length : 0, shortcutTarget, shortcutError, isCloudPlaceholder, needsExact);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
            })
            .OfType<FileEntry>()
            .OrderBy(entry => entry, Comparer<FileEntry>.Create((first, second) => { token.ThrowIfCancellationRequested(); return comparer.Compare(first, second); }))
            .ToList();
    }

    private double CalculateNaturalHeight(int entryCount)
    {
        double body = entryCount == 0
            ? 72
            : _preferences.Grid
                ? Math.Ceiling(entryCount / (double)_preferences.GridColumns) * 80
                : entryCount * 36;
        return Math.Min(_preferences.PanelMaxHeight, HeaderHeight + body + 22) + 2 * ShadowMargin;
    }

    private void ApplyEntriesSnapshot(List<FileEntry> entries, bool deferBackgroundWork)
    {
        string[] selected = State.SelectedPaths;
        _allEntries = entries;
        var visibleEntries = _filterQuery.Length == 0
            ? entries
            : entries.Where(entry => EntryFilter.Matches(entry.Name, _filterQuery, ChineseInitials.Resolve)).ToList();
        _applyingEntries = true;
        try
        {
            _list.ItemsSource = visibleEntries; EntryCount = entries.Count;
            foreach (var entry in visibleEntries.Where(entry => selected.Contains(entry.FullPath, StringComparer.OrdinalIgnoreCase))) _list.SelectedItems.Add(entry);
        }
        finally { _applyingEntries = false; _selectionOverride = false; }
        if (_filterOpen)
        {
            _syncingFilterBox = true;
            try { _filterBox.Text = _filterQuery; }
            finally { _syncingFilterBox = false; }
            _filterPlaceholder.Visibility = _filterQuery.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _filterCount.Text = _filterQuery.Length == 0 ? I18n.F("panel.filterCount.all", entries.Count) : visibleEntries.Count == 0 ? I18n.T("panel.filterCount.none") : $"{visibleEntries.Count}/{entries.Count}";
            _filterBar.Visibility = Visibility.Visible;
        }
        if (deferBackgroundWork)
            ScheduleDeferredExactIconLoading(entries);
        else
            StartExactIconLoading(entries);
        _naturalHeight = CalculateNaturalHeight(entries.Count);
        Height = _naturalHeight;
        UpdateEmptyState(visibleEntries.Count);
        UpdateCount();
    }

    internal async Task ReloadAsync()
    {
        if (_closed || _retiring) return;
        if ((_controller.InteractionPaused || !IsVisible) && _list.ItemsSource != null) { _refreshPending = true; return; }
        if (!AccessPolicy.Allows(State.Path) || !Directory.Exists(State.Path)) { _controller.CheckMissingDirectories(); return; }
        if (_loading) { _refreshPending = true; return; }
        _refreshPending = false; _refreshSince = 0;
        RememberKeyboardFocus();
        if (!_selectionOverride) CaptureState();
        _loading = true;
        using var cancellation = new CancellationTokenSource();
        _readCancellation = cancellation; ReadCancelled = false;
        _readFinished = new(TaskCreationOptions.RunContinuationsAsynchronously); _readStarted.TrySetResult();
        var token = cancellation.Token;
        var prefetch = _initialPrefetch;
        _initialPrefetch = null;
        try
        {
            List<FileEntry>? entries = null;
            if (prefetch != null && prefetch.IsFreshFor(State.Path))
            {
                entries = await prefetch.Task;
                token.ThrowIfCancellationRequested();
            }
            entries ??= await Task.Run(() => EnumerateEntries(State.Path, _preferences, token, _controller.Checking), token);
            if (_closed || _retiring) return;
            if (_controller.InteractionPaused && _list.ItemsSource != null) { _refreshPending = true; return; }
            // Reads can be slow. Use the latest visible selection and scroll, rather than the snapshot from read start.
            if (!_selectionOverride) CaptureState();
            double offset = State.ScrollOffset;
            bool deferDuringReveal = _revealing && !_controller.Checking && _preferences.Animations && SystemParameters.ClientAreaAnimation;
            ApplyEntriesSnapshot(entries, deferBackgroundWork: deferDuringReveal);
            // Apply the loaded items even while a gesture animation keeps the renderer busy.
            await Dispatcher.InvokeAsync(() => { _list.UpdateLayout(); FindScroll()?.ScrollToVerticalOffset(offset); UpdateBranchHighlight(); }, DispatcherPriority.Loaded);
            if (!_closed && !_retiring)
            {
                _controller.PanelResized(this);
                if (_restoreKeyboardFocus && IsActive && (_list.IsKeyboardFocusWithin || Keyboard.FocusedElement == null || ReferenceEquals(Keyboard.FocusedElement, this)))
                {
                    var focused = _list.SelectedItem;
                    FocusWithoutChangingSelection(focused == null ? null : _list.ItemContainerGenerator.ContainerFromItem(focused) as ListBoxItem, true);
                }
                _restoreKeyboardFocus = false;
            }
        }
        catch (Exception) when (cancellation.IsCancellationRequested) { ReadCancelled = true; }
        catch (Exception error) { if (!_closed) _count.Text = I18n.T("panel.readError"); Paths.Log("Read folder: " + error.Message); }
        finally { _loading = false; _readCancellation = null; _readFinished.TrySetResult(); if (!_selectionOverride) CaptureState(); if (_refreshPending && !_controller.InteractionPaused) QueueRefresh(); }
    }
    private void CancelIconLoading()
    {
        try { _iconCancellation?.Cancel(); } catch (ObjectDisposedException) { }
        _deferredExactIconEntries = null;
        _deferredExactIconsTcs?.TrySetResult();
        _deferredExactIconsTcs = null;
    }
    private void ScheduleDeferredExactIconLoading(List<FileEntry> entries)
    {
        CancelIconLoading();
        _exactIconsFinished.TrySetResult();
        if (!entries.Any(entry => entry.NeedsExactIcon)) return;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _exactIconsFinished = done;
        _deferredExactIconsTcs = done;
        _deferredExactIconEntries = entries;
    }
    private void StartExactIconLoading(List<FileEntry> entries, TaskCompletionSource? existingDone = null)
    {
        if (existingDone == null)
        {
            CancelIconLoading();
            _exactIconsFinished.TrySetResult();
        }
        var targets = entries.Where(entry => entry.NeedsExactIcon).ToArray();
        if (targets.Length == 0) { existingDone?.TrySetResult(); return; }
        var done = existingDone ?? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _exactIconsFinished = done;
        var cts = new CancellationTokenSource();
        _iconCancellation = cts;
        _ = LoadExactIconsAsync(targets, cts, done);
    }
    private async Task LoadExactIconsAsync(FileEntry[] targets, CancellationTokenSource cts, TaskCompletionSource done)
    {
        var token = cts.Token;
        try
        {
            foreach (var entry in targets)
            {
                if (_closed || _retiring || token.IsCancellationRequested) break;
                var exact = await ShellIcons.ForExactAsync(entry.FullPath, entry.Modified, token);
                if (exact != null && !_closed && !_retiring && !token.IsCancellationRequested)
                    entry.Icon = exact;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Paths.Log("Exact icons: " + error.Message); }
        finally
        {
            if (ReferenceEquals(_iconCancellation, cts)) _iconCancellation = null;
            cts.Dispose();
            done.TrySetResult();
        }
    }
    internal FileEntry? EntryFor(string path) => _list.Items.OfType<FileEntry>().FirstOrDefault(entry => MatchesBranch(entry, path));
    private void UpdateCount()
    {
        int selected = _list.SelectedItems.Count;
        if (HasFilter)
        {
            _count.Text = _list.Items.Count == 0
                ? I18n.F("panel.summary.filterNone", EntryCount)
                : I18n.F("panel.summary.filter", _list.Items.Count, EntryCount) + (selected > 0 ? I18n.F("panel.summary.selectedSuffix", selected) : "");
            return;
        }
        string summary = EntryCount == 0
            ? I18n.T("panel.summary.empty")
            : selected == 0
                ? I18n.F("panel.summary.items", EntryCount)
                : I18n.F("panel.summary.itemsSelected", EntryCount, selected);
        if (Level > 0 && selected == 0 && Path.GetDirectoryName(State.Path) is { Length: > 0 } parent)
            _count.Text = $"{Paths.DisplayName(parent)}  {summary}";
        else
            _count.Text = summary;
    }
    internal void RememberKeyboardFocus() { if (IsActive && _list.IsKeyboardFocusWithin) _restoreKeyboardFocus = true; }
    internal void FocusForKeyboard() => FocusEntryForKeyboard(null);
    internal void FocusEntryForKeyboard(string? path)
    {
        if (_list.Items.Count == 0) { _list.Focus(); return; }
        object? entry = path != null ? _list.Items.OfType<FileEntry>().FirstOrDefault(item => MatchesBranch(item, path)) : null;
        entry ??= _list.SelectedItem ?? _list.Items[0];
        if (path != null || _list.SelectedItem == null)
        {
            _list.SelectedItems.Clear();
            _list.SelectedItem = entry;
        }
        _list.ScrollIntoView(entry); _list.UpdateLayout();
        FocusWithoutChangingSelection(_list.ItemContainerGenerator.ContainerFromItem(entry) as ListBoxItem, false);
    }
    private void FocusWithoutChangingSelection(ListBoxItem? item, bool preserveScroll)
    {
        // WPF can collapse an Extended selection when an item receives keyboard focus.
        // A filesystem refresh must restore focus without changing the user's selected group.
        object[] selected = _list.SelectedItems.Cast<object>().ToArray();
        double? offset = preserveScroll ? FindScroll()?.VerticalOffset : null;
        if (item == null) _list.Focus(); else item.Focus();
        if (!selected.ToHashSet().SetEquals(_list.SelectedItems.Cast<object>()))
        {
            _list.SelectedItems.Clear();
            foreach (var entry in selected) _list.SelectedItems.Add(entry);
        }
        if (offset is { } saved) FindScroll()?.ScrollToVerticalOffset(saved);
    }
    internal void ResumeRefresh() { if (_refreshPending) { _refreshSince = Environment.TickCount64 - 1000; QueueRefresh(); } }
    internal void ApplyChanges(IEnumerable<ShellChange> changes, bool selectArrivals = true)
    {
        var arriving = new List<string>();
        foreach (var change in changes)
        {
            if (change.Actual == null || change.Action == FileAction.Recycle) continue;
            if (FileOperations.Same(Path.GetDirectoryName(change.Actual), State.Path)) arriving.Add(change.Actual);
            if (change.Action != FileAction.Copy && change.Action != FileAction.NewFolder) State.SelectedPaths = State.SelectedPaths.Select(path => FileOperations.Same(path, change.Original) ? change.Actual : path).ToArray();
        }
        if (selectArrivals && arriving.Count > 0) State.SelectedPaths = arriving.ToArray();
        _selectionOverride = true;
    }
    private void EnsureWatcherStarted()
    {
        if (_watcherStarted || _closed || _retiring) return;
        _watcherStarted = true;
        StartWatcher();
    }
    private void StartWatcher()
    {
        if (_closed || _retiring) return;
        try
        {
            _watcher = new FileSystemWatcher(State.Path) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite, IncludeSubdirectories = false };
            FileSystemEventHandler changed = (_, _) => QueueRefresh(); _watcher.Created += changed; _watcher.Deleted += changed; _watcher.Changed += changed;
            _watcher.Renamed += (_, args) =>
            {
                if (!_closed) Dispatcher.BeginInvoke(() => { if (!_closed) { var change = new ShellChange(FileAction.Rename, args.OldFullPath, args.FullPath, null, 0); _controller.ObserveRename(change); ApplyChanges([change], false); } QueueRefresh(); });
            };
            _watcher.Error += (_, _) => QueueRefresh(); _watcher.EnableRaisingEvents = true;
        }
        catch (Exception error) { Paths.Log("Watcher: " + error.Message); }
    }
    private void QueueRefresh()
    {
        if (_closed || _retiring || Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        Dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            if (_closed || _retiring) return;
            _refreshPending = true;
            if (!IsVisible) return;
            long now = Environment.TickCount64;
            if (_refreshSince == 0) _refreshSince = now;
            // Quiet bursts settle for 180 ms; continuous updates must still appear within about a second.
            _refreshTimer.Stop();
            _refreshTimer.Interval = TimeSpan.FromMilliseconds(Math.Min(180, Math.Max(10, 1000 - (now - _refreshSince))));
            _refreshTimer.Start();
        });
    }
    internal void CaptureState()
    {
        if (_applyingEntries || _selectionOverride || _closed || _retiring || _list.ItemsSource == null) return;
        State.SelectedPaths = _list.SelectedItems.OfType<FileEntry>().Select(entry => entry.FullPath).ToArray(); State.ScrollOffset = FindScroll()?.VerticalOffset ?? 0;
    }
    private ScrollViewer? FindScroll() => VisualDescendants(_list).OfType<ScrollViewer>().FirstOrDefault();
    internal object ScrollMetrics => new { path = State.Path, savedOffset = State.ScrollOffset, selected = State.SelectedPaths, FindScroll()?.ExtentHeight, FindScroll()?.ViewportHeight, FindScroll()?.ScrollableHeight, FindScroll()?.VerticalOffset, FindScroll()?.CanContentScroll };
    internal int FirstRowColumns
    {
        get
        {
            var bounds = _list.Items.OfType<FileEntry>().Take(4).Select(entry => ItemBounds(entry.FullPath)).Where(rect => rect != null).Select(rect => rect!.Value).ToArray();
            return bounds.Length == 0 ? 0 : bounds.Count(rect => Math.Abs(rect.Y - bounds[0].Y) < 2);
        }
    }
    internal string LastEntryPath => _list.Items.OfType<FileEntry>().Last().FullPath;
    internal ScreenPoint? IconCenterFor(string path)
    {
        var entry = _list.Items.OfType<FileEntry>().FirstOrDefault(item => MatchesBranch(item, path));
        if (entry != null && _list.ItemContainerGenerator.ContainerFromItem(entry) is ListBoxItem item)
        {
            var image = VisualDescendants(item).OfType<Image>().FirstOrDefault();
            if (image != null && PresentationSource.FromVisual(image) != null) return Bounds(image).Center;
        }
        return null;
    }
    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++) { var child = VisualTreeHelper.GetChild(parent, index); yield return child; foreach (var descendant in VisualDescendants(child)) yield return descendant; }
    }
    internal static ScreenRect Bounds(FrameworkElement element)
    {
        var start = element.PointToScreen(new Point()); var end = element.PointToScreen(new Point(element.ActualWidth, element.ActualHeight)); return new(start.X, start.Y, end.X - start.X, end.Y - start.Y);
    }
    internal ScreenRect ScreenBounds
    {
        get
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            if (hwnd != 0 && Native.TryGetWindowBoundsPhysical(hwnd, out var actual)) return actual;
            return _physicalBounds ?? new(Left * Native.Scale, Top * Native.Scale, Width * Native.Scale, Height * Native.Scale);
        }
    }
    internal ScreenRect CardBounds => Bounds(_card);
    internal ScreenRect InteractiveBounds
    {
        get
        {
            var outer = ScreenBounds;
            double margin = ShadowMargin * Native.ScaleForPoint(outer.Center);
            return outer.Width > margin * 2 && outer.Height > margin * 2
                ? new(outer.X + margin, outer.Y + margin, outer.Width - margin * 2, outer.Height - margin * 2)
                : outer;
        }
    }
    internal void EnsureEntryVisible(string path)
    {
        var entry = _list.Items.OfType<FileEntry>().FirstOrDefault(entry => MatchesBranch(entry, path));
        if (entry != null) { _list.ScrollIntoView(entry); _list.UpdateLayout(); }
    }
    internal bool CheckInsertion(string path, bool after)
    {
        EnsureEntryVisible(path);
        var entry = _list.Items.OfType<FileEntry>().First(item => FileOperations.Same(item.FullPath, path));
        var item = (ListBoxItem)_list.ItemContainerGenerator.ContainerFromItem(entry);
        var rect = item.TransformToAncestor(_list).TransformBounds(new Rect(item.RenderSize));
        var point = _preferences.Grid ? new Point(after ? rect.Right - 2 : rect.Left + 2, rect.Top + 2) : new Point(rect.Left + 8, after ? rect.Bottom - 2 : rect.Top + 2);
        var result = ResolveDrop(point, [path]); ShowInsertion(result.Start, result.End);
        return result.Placement != null && result.Start != null && _insertion?.Start != null && result.Folder == null;
    }
    internal ScreenRect? ItemBounds(string path)
    {
        var entry = _list.Items.OfType<FileEntry>().FirstOrDefault(entry => MatchesBranch(entry, path)); return entry != null && _list.ItemContainerGenerator.ContainerFromItem(entry) is ListBoxItem item && PresentationSource.FromVisual(item) != null ? Bounds(item) : null;
    }
    internal bool BranchHighlighted(string path) => _list.ItemContainerGenerator.ContainerFromItem(_list.Items.OfType<FileEntry>().FirstOrDefault(entry => MatchesBranch(entry, path))!) is ListBoxItem item && BranchVisual.GetIsActive(item);
    internal string BranchDirectionGlyph(string path) => _list.ItemContainerGenerator.ContainerFromItem(_list.Items.OfType<FileEntry>().FirstOrDefault(entry => MatchesBranch(entry, path))!) is ListBoxItem item ? BranchVisual.GetDirectionGlyph(item) : "";
    internal Color ItemBackgroundColor(string path) => _list.ItemContainerGenerator.ContainerFromItem(_list.Items.OfType<FileEntry>().FirstOrDefault(entry => MatchesBranch(entry, path))!) is ListBoxItem item && item.Background is SolidColorBrush brush ? brush.Color : default;
    internal bool ItemHasTooltip(string path)
    {
        var entry = _list.Items.OfType<FileEntry>().FirstOrDefault(item => MatchesBranch(item, path));
        if (entry == null || _list.ItemContainerGenerator.ContainerFromItem(entry) is not ListBoxItem item) return false;
        return VisualDescendants(item).OfType<FrameworkElement>().Any(element => element.ToolTip != null);
    }
    internal void SetCheckSelection(string path, double offset)
    {
        _list.SelectedItems.Clear();
        var entry = _list.Items.OfType<FileEntry>().FirstOrDefault(item => MatchesBranch(item, path));
        if (entry != null) _list.SelectedItem = entry;
        FindScroll()?.ScrollToVerticalOffset(offset); _list.UpdateLayout(); CaptureState();
    }
    internal ScreenSize LayoutSize => LayoutSizeFor(SourceRow.Center);
    internal ScreenSize LayoutSizeFor(ScreenPoint anchorPoint)
    {
        double scale = Native.ScaleForPoint(anchorPoint);
        return new((_preferences.PanelWidth + 2 * ShadowMargin) * scale, _naturalHeight * scale);
    }
    internal void Place(ScreenRect rect, ExpandDirection? direction = null)
    {
        if (direction != null) ActualDirection = direction.Value;
        _physicalBounds = rect;
        double scale = Native.ScaleForPoint(rect.Center);
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0) Native.SetWindowBoundsPhysical(hwnd, rect);
        else { Width = rect.Width / scale; Height = rect.Height / scale; Left = rect.X / scale; Top = rect.Y / scale; }
    }
    internal void Reveal(ExpandDirection direction)
    {
        int version = ++_animationVersion; _revealing = true; _revealSince = Environment.TickCount64;
        BeginAnimation(OpacityProperty, null);
        _slide.BeginAnimation(TranslateTransform.XProperty, null);
        _slide.BeginAnimation(TranslateTransform.YProperty, null);
        double startOpacity = !_prefetchedApplied && !Ready.IsCompleted ? 1 : 0.65;
        Opacity = startOpacity;
        if (_preferences.Animations && SystemParameters.ClientAreaAnimation)
        {
            _slide.X = direction == ExpandDirection.Right ? -8 : direction == ExpandDirection.Left ? 8 : 0;
            _slide.Y = direction == ExpandDirection.Down ? -8 : direction == ExpandDirection.Up ? 8 : 0;
        }
        else
        {
            _slide.X = 0;
            _slide.Y = 0;
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Show();
        if (_controller.Checking) Native.SendToBack(new WindowInteropHelper(this).Handle);
        ResumeRefresh();
        if (_closed || _retiring || version != _animationVersion) return;
        direction = ActualDirection;
        if (!_preferences.Animations || !SystemParameters.ClientAreaAnimation)
        {
            _revealing = false;
            _card.CacheMode = null;
            _slide.BeginAnimation(TranslateTransform.XProperty, null);
            _slide.BeginAnimation(TranslateTransform.YProperty, null);
            _slide.X = 0; _slide.Y = 0;
            Opacity = 1;
            OnRevealSettled();
            return;
        }
        double x = direction == ExpandDirection.Right ? -8 : direction == ExpandDirection.Left ? 8 : 0;
        double y = direction == ExpandDirection.Down ? -8 : direction == ExpandDirection.Up ? 8 : 0;
        _slide.X = x;
        _slide.Y = y;
        // Cache the card surface as a single GPU texture during the 190ms slide+fade so WPF doesn't re-rasterize
        // every visible row's text & icons on each frame; release immediately on completion for crisp ClearType.
        nint hwnd = new WindowInteropHelper(this).Handle;
        double scale = Native.ScaleForWindow(hwnd);
        _card.CacheMode = new BitmapCache { RenderAtScale = scale, EnableClearType = true };

        int refreshRate = Native.MonitorRefreshRate(SourceRow.Center);
        var duration = TimeSpan.FromMilliseconds(_preferences.AnimationMilliseconds);
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var opacityAnim = new DoubleAnimation(startOpacity, 1, duration);
        var slideXAnim = new DoubleAnimation(x, 0, duration) { EasingFunction = ease };
        var slideYAnim = new DoubleAnimation(y, 0, duration) { EasingFunction = ease };
        Timeline.SetDesiredFrameRate(opacityAnim, refreshRate);
        Timeline.SetDesiredFrameRate(slideXAnim, refreshRate);
        Timeline.SetDesiredFrameRate(slideYAnim, refreshRate);
        opacityAnim.Completed += (_, _) =>
        {
            if (version == _animationVersion)
            {
                _revealing = false;
                _card.CacheMode = null;
                OnRevealSettled();
            }
        };
        BeginAnimation(OpacityProperty, opacityAnim);
        _slide.BeginAnimation(TranslateTransform.XProperty, slideXAnim);
        _slide.BeginAnimation(TranslateTransform.YProperty, slideYAnim);
    }
    private void OnRevealSettled()
    {
        if (_closed || _retiring) return;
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
        _revealing = false;
        _card.CacheMode = null;
        OnRevealSettled();
        Hide();
    }
    internal void ForceCloseImmediately()
    {
        if (_closed) return;
        _retiring = true;
        _revealing = false;
        _card.CacheMode = null;
        CancelInlineRename();
        ++_animationVersion;
        _readCancellation?.Cancel();
        CancelIconLoading();
        _watcher?.Dispose();
        _refreshTimer.Stop();
        Close();
    }
    internal void Retire(bool immediate = false)
    {
        if (_closed || _retiring) return;
        _retiring = true; _revealing = false; _card.CacheMode = null; CancelInlineRename(); ++_animationVersion; IsHitTestVisible = false; _readCancellation?.Cancel(); CancelIconLoading(); _watcher?.Dispose(); _refreshTimer.Stop();
        // Immediately make the retiring HWND click-through at the Win32 level so WindowFromPoint never hits a fading ghost panel.
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0) Native.MakePassiveOverlay(hwnd);
        if (immediate || !IsVisible || !_preferences.Animations) { Close(); return; }
        var failsafe = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        failsafe.Tick += (_, _) => { failsafe.Stop(); if (!_closed) Close(); };
        failsafe.Start();
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(90));
        fade.Completed += (_, _) => { failsafe.Stop(); if (!_closed) Close(); };
        BeginAnimation(OpacityProperty, fade);
    }
}
