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

internal sealed partial class PanelWindow : Window
{
    internal const double ShadowMargin = 6;
    private const double HeaderHeight = 64;
    private const int LoadingMessageDelayMilliseconds = 280;
    private const int ContentFadeMilliseconds = 110;
    private static DataTemplate? _listItemTemplate;
    private static DataTemplate? _gridItemTemplate;
    private readonly BrowserController _controller;
    private Preferences _preferences;
    private readonly ListBox _list;
    private readonly Grid _contentHost;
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
    private readonly TranslateTransform _contentSlide = new();
    private ScrollViewer? _scroller;
    private bool _scrollFeedbackPending;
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
    private TaskCompletionSource? _openingSlide;
    private bool _readingInitialEntries;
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
    internal int RealizedEntryCount => VisualDescendants(_list).OfType<ListBoxItem>().Count();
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
    internal bool IsShowingLoadingMessage => _loading && _list.ItemsSource == null && _count.IsVisible;
    internal bool IsContentInteractive => _contentHost.IsHitTestVisible;
    internal bool IsOpeningSlideActive => _revealing;
    internal bool IsContentSlideActive => _contentSlide.HasAnimatedProperties;

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        HasPresentedContent = true;
        if (DesktopGestureId != 0)
            Paths.TraceInput($"Gesture {DesktopGestureId}: panel rendered, contentReady={Ready.IsCompleted}, topmost={Topmost}, centerHit={Native.DescribeWindowAt(CardBounds.Center)}.");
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
        _count = new TextBlock { Foreground = Palette.Muted, FontSize = 10.5, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, Text = I18n.T("panel.loading"), Visibility = Visibility.Hidden };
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
            if (_applyingEntries) return;
            CaptureState();
            UpdateSelectionFeedback();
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
            if (_applyingEntries) return;
            State.ScrollOffset = FindScroll()?.VerticalOffset ?? 0;
            _controller.CancelCandidate(this);
            if (_scrollFeedbackPending) return;
            _scrollFeedbackPending = true;
            Dispatcher.BeginInvoke(() =>
            {
                _scrollFeedbackPending = false;
                if (_closed || _retiring) return;
                UpdateBranchHighlight();
                RefreshHoverAtCursor();
            }, DispatcherPriority.Background);
        }));
        _contentHost = new Grid { Opacity = 0, IsHitTestVisible = false, RenderTransform = _contentSlide };
        _contentHost.Children.Add(_list);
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
        _contentHost.Children.Add(_emptyHint);
        dock.Children.Add(_contentHost);
        _card.MouseEnter += (_, _) => _controller.AutoFocusPanelOnHover(this);
        Activated += (_, _) => _controller.OnPanelActivated(this);

        // If background prefetch already finished before Show(), bind entries and compute exact final height
        // before the HWND is even created, avoiding a 144px -> full-height reallocation flash on the first layer.
        if (_initialPrefetch is { } readyPrefetch && readyPrefetch.IsFreshFor(State.Path, _preferences) && readyPrefetch.Task.IsCompletedSuccessfully && readyPrefetch.Task.Result is { } readyEntries)
        {
            _initialPrefetch = null;
            ApplyEntriesSnapshot(readyEntries, deferBackgroundWork: !controller.Checking && _preferences.Animations && SystemParameters.ClientAreaAnimation);
            ShowDirectoryContent(animate: false);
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
                    if (_list.ItemsSource == null) EnsureWatcherStarted();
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
            StopOpeningSlide();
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

    internal FileEntry? EntryFor(string path) => _list.Items.OfType<FileEntry>().FirstOrDefault(entry => MatchesBranch(entry, path));
    private void UpdateSelectionFeedback()
    {
        UpdateCount();
        if (_list.SelectedItems.Count >= 2) _controller.CancelCandidate(this);
        if (_controller.IsPreviewOpen && _list.SelectedItems.Count == 1 && _list.SelectedItem is FileEntry entry)
            _controller.SyncPreviewSelection(this, entry);
    }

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
    internal void CaptureState()
    {
        if (_applyingEntries || _selectionOverride || _closed || _retiring || _list.ItemsSource == null) return;
        State.SelectedPaths = _list.SelectedItems.OfType<FileEntry>().Select(entry => entry.FullPath).ToArray(); State.ScrollOffset = FindScroll()?.VerticalOffset ?? 0;
    }
    private ScrollViewer? FindScroll()
        => _scroller ??= VisualDescendants(_list).OfType<ScrollViewer>().FirstOrDefault();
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
}
