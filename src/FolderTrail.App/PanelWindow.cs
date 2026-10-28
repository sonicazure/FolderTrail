using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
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
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using FolderTrail.Core;
using ExpandDirection = FolderTrail.Core.ExpandDirection;

namespace FolderTrail;

internal sealed class PanelWindow : Window
{
    internal const double ShadowMargin = 6;
    private const double HeaderHeight = 102;
    private readonly BrowserController _controller;
    private Preferences _preferences;
    private readonly ListBox _list;
    private readonly Border _card;
    private readonly TextBlock _count;
    private readonly TranslateTransform _slide = new();
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private FileSystemWatcher? _watcher;
    private int _refreshQueued;
    private long _refreshSince;
    private CancellationTokenSource? _readCancellation;
    private readonly TaskCompletionSource _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource _readFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task ReadStarted => _readStarted.Task;
    internal Task ReadFinished => _readFinished.Task;
    internal bool ReadCancelled { get; private set; }
    internal static int CheckReadDelayMilliseconds { get; set; }
    private bool _loading, _closed, _refreshPending, _retiring, _selectionOverride, _restoreKeyboardFocus, _applyingEntries;
    private string? _activeBranch;
    private int _animationVersion;
    private Point? _dragStart;
    private string[]? _dragPaths;
    private string[]? _dropPaths;
    private bool _dropAllowed;
    private ListBoxItem? _dropTarget;
    private DropInsertionAdorner? _insertion;
    private sealed record DropPosition(string Target, ManualPlacement? Placement, ListBoxItem? Folder, Point? Start, Point End);
    internal string[] EntryNames => _list.Items.OfType<FileEntry>().Select(entry => entry.Name).ToArray();
    private bool _pressedWasSelected;
    private (string Target, bool Copy)? _desktopDrop;
    private double _naturalHeight = HeaderHeight + 80;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Ready => _ready.Task;
    internal int Level { get; }
    internal LevelState State { get; }
    internal int EntryCount { get; private set; }
    internal Color CardColor => (_card.Background as SolidColorBrush)?.Color ?? default;
    internal Color ScrollbarColor => (VisualDescendants(_list).OfType<Thumb>().FirstOrDefault()?.Background as SolidColorBrush)?.Color ?? default;
    internal ScreenRect SourceRow { get; set; }
    internal ExpandDirection ActualDirection { get; private set; }
    internal void UpdatePreferences(Preferences preferences) => _preferences = preferences;

    internal PanelWindow(BrowserController controller, Preferences preferences, int level, LevelState state)
    {
        _controller = controller; _preferences = preferences; Level = level; State = state;
        ActualDirection = state.Direction;
        Title = "径览 · " + Paths.DisplayName(state.Path);
        Width = preferences.PanelWidth + 2 * ShadowMargin; Height = HeaderHeight + 80;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; AllowsTransparency = true;
        ShowInTaskbar = Program.UiCheck && !controller.Checking; ShowActivated = false; Topmost = !controller.Checking;
        Background = Brushes.Transparent; Foreground = Palette.Foreground;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"); FontSize = 12;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        Resources.Add(typeof(ToolTip), PanelStyles.Tooltip());
        ToolTipService.SetShowDuration(this, 10000);
        _card = new Border
        {
            Margin = new Thickness(ShadowMargin), CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(1), BorderBrush = Palette.Border, Background = Palette.Background,
            RenderTransform = _slide
        };
        var layers = new Grid();
        layers.Children.Add(new Border { Margin = new Thickness(ShadowMargin), CornerRadius = new CornerRadius(9), Background = Palette.Background, IsHitTestVisible = false, RenderTransform = _slide, CacheMode = new BitmapCache { RenderAtScale = Native.Scale }, Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = .18, Color = Colors.Black } });
        layers.Children.Add(_card);
        var dock = new DockPanel(); _card.Child = dock; Content = new AdornerDecorator { Child = layers };
        var header = new Border { Height = HeaderHeight, Background = Palette.Header, CornerRadius = new CornerRadius(8, 8, 0, 0), BorderBrush = Palette.Border, BorderThickness = new Thickness(0, 0, 0, 1) };
        var headerGrid = new Grid { Margin = new Thickness(16, 12, 12, 10) };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition());
        headerGrid.Children.Add(new Border { Background = Palette.Accent, CornerRadius = new CornerRadius(1) });
        var details = new StackPanel { Margin = new Thickness(12, 0, 0, 0) }; Grid.SetColumn(details, 1); headerGrid.Children.Add(details);
        details.Children.Add(new TextBlock { Text = Paths.DisplayName(state.Path), FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 24, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = state.Path });
        details.Children.Add(new TextBlock { Text = state.Path, FontSize = 10.5, LineHeight = 13, Height = 29, Margin = new Thickness(0, 3, 0, 2), TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Palette.Muted, ToolTip = state.Path });
        _count = new TextBlock { Foreground = Palette.Muted, FontSize = 10.5, Text = "正在读取…" }; details.Children.Add(_count);
        header.Child = headerGrid; DockPanel.SetDock(header, Dock.Top); dock.Children.Add(header);
        _list = new ListBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Palette.Foreground, SelectionMode = SelectionMode.Extended, Padding = new Thickness(5, 6, 5, 6), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        System.Windows.Automation.AutomationProperties.SetName(_list, Paths.DisplayName(state.Path) + "中的文件");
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
        _list.SelectionChanged += (_, _) => { CaptureState(); UpdateCount(); }; PreviewKeyDown += OnKeyDown;
        _list.AllowDrop = true;
        _list.DragOver += OnDragOver; _list.Drop += OnDrop;
        _card.AllowDrop = true;
        _card.DragOver += OnDragOver; _card.Drop += OnDrop;
        _card.DragLeave += (_, _) => ClearDropFeedback();
        _list.PreviewMouseMove += OnDragMove;
        _list.QueryContinueDrag += OnQueryContinueDrag;
        _list.ContextMenu = BackgroundMenu();
        header.ContextMenu = BackgroundMenu();
        var more = new Button { Content = "⋯", Width = 24, Height = 24, Margin = new Thickness(0, -5, -5, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Palette.Muted, FontSize = 18, Padding = new Thickness(0), ToolTip = "文件夹操作与排序", ContextMenu = BackgroundMenu() };
        System.Windows.Automation.AutomationProperties.SetName(more, "文件夹操作与排序");
        more.Click += (_, _) => { more.ContextMenu.PlacementTarget = more; more.ContextMenu.Placement = PlacementMode.Bottom; more.ContextMenu.IsOpen = true; };
        Grid.SetColumn(more, 1); headerGrid.Children.Add(more);
        _list.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, _) =>
        {
            CaptureState(); UpdateBranchHighlight(); _controller.CancelCandidate(this);
            Dispatcher.BeginInvoke(new Action(RefreshHoverAtCursor), DispatcherPriority.Background);
        }));
        dock.Children.Add(_list);
        Loaded += async (_, _) => { try { await ReloadAsync(); StartWatcher(); } finally { _ready.TrySetResult(); } };
        Closed += (_, _) => { _closed = true; _readCancellation?.Cancel(); _watcher?.Dispose(); _refreshTimer.Stop(); _ready.TrySetResult(); };
        _refreshTimer.Tick += async (_, _) => { _refreshTimer.Stop(); await ReloadAsync(); _controller.CheckMissingDirectories(); };
    }

    private Style MakeContainerStyle()
    {
        var style = PanelStyles.Row(_preferences.Grid, _preferences.PanelWidth, _preferences.GridColumns);
        style.Setters.Add(new EventSetter(MouseEnterEvent, new MouseEventHandler(OnItemEnter)));
        style.Setters.Add(new EventSetter(MouseLeaveEvent, new MouseEventHandler(OnItemLeave)));
        style.Setters.Add(new EventSetter(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnItemDown)));
        style.Setters.Add(new EventSetter(MouseLeftButtonDownEvent, new MouseButtonEventHandler(OnItemPressed)) { HandledEventsToo = true });
        style.Setters.Add(new EventSetter(PreviewMouseRightButtonDownEvent, new MouseButtonEventHandler(OnItemRightDown)));
        style.Setters.Add(new EventSetter(Control.MouseDoubleClickEvent, new MouseButtonEventHandler(OnItemDoubleClick)));
        style.Setters.Add(new EventSetter(FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is ListBoxItem item) BranchVisual.SetIsActive(item, item.DataContext is FileEntry entry && string.Equals(entry.FullPath, _activeBranch, StringComparison.OrdinalIgnoreCase));
        })));
        return style;
    }
    private DataTemplate MakeTemplate(bool grid)
    {
        var template = new DataTemplate(typeof(FileEntry));
        var layout = new FrameworkElementFactory(grid ? typeof(StackPanel) : typeof(DockPanel));
        layout.SetBinding(ToolTipProperty, new Binding(nameof(FileEntry.Name))); layout.SetValue(ToolTipService.InitialShowDelayProperty, 500);
        layout.SetValue(ToolTipService.ShowDurationProperty, 10000);
        var icon = new FrameworkElementFactory(typeof(Image)); icon.SetBinding(Image.SourceProperty, new Binding(nameof(FileEntry.Icon)));
        icon.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
        icon.SetValue(FrameworkElement.WidthProperty, grid ? 30d : 16d); icon.SetValue(FrameworkElement.HeightProperty, grid ? 30d : 16d);
        icon.SetValue(FrameworkElement.MarginProperty, grid ? new Thickness(0, 3, 0, 6) : new Thickness(0, 0, 8, 0));
        if (!grid) icon.SetValue(DockPanel.DockProperty, Dock.Left); layout.AppendChild(icon);
        var name = new FrameworkElementFactory(typeof(TextBlock)); name.SetBinding(TextBlock.TextProperty, new Binding(nameof(FileEntry.Name)));
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis); name.SetValue(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center);
        if (grid) { name.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Center); name.SetValue(TextBlock.FontSizeProperty, 10.5); }
        layout.AppendChild(name); template.VisualTree = layout; return template;
    }
    internal void SetActiveBranch(string? path) { _activeBranch = path; UpdateBranchHighlight(); }
    private void UpdateBranchHighlight()
    {
        foreach (var item in VisualDescendants(_list).OfType<ListBoxItem>())
            BranchVisual.SetIsActive(item, item.DataContext is FileEntry entry && string.Equals(entry.FullPath, _activeBranch, StringComparison.OrdinalIgnoreCase));
    }
    private void OnItemEnter(object sender, MouseEventArgs args)
    {
        if (!_retiring && sender is ListBoxItem { DataContext: FileEntry { IsDirectory: true } entry } item) _controller.Candidate(this, entry, Bounds(item));
    }
    private void OnItemLeave(object sender, MouseEventArgs args) => _controller.CancelCandidate(this);
    private void OnItemDown(object sender, MouseButtonEventArgs args)
    {
        if (_controller.Checking || _controller.Busy || sender is not ListBoxItem { DataContext: FileEntry pressed } pressedItem) return;
        _dragStart = args.GetPosition(_list);
        _pressedWasSelected = pressedItem.IsSelected;
        _dragPaths = _pressedWasSelected ? SelectedPaths() : [pressed.FullPath];
        if (Program.UiCheck) Paths.Log("Drag press: " + pressed.Name + "; list=" + _dragStart + "; screen=" + Native.Cursor());
        if (Keyboard.Modifiers == ModifierKeys.None && sender is ListBoxItem { DataContext: FileEntry { IsDirectory: true } entry } item)
        {
            var icon = VisualDescendants(item).OfType<Image>().FirstOrDefault();
            _controller.BeginHold(this, entry, Bounds(item), Native.Cursor(), icon == null ? Bounds(item).Center : Bounds(icon).Center);
        }
    }
    private void OnItemPressed(object sender, MouseButtonEventArgs args)
    {
        // Capture the native Ctrl/Shift selection after ListBoxItem processes the press.
        // Later MouseEnter selection changes must never replace the pressed drag source.
        if (_dragStart == null || _pressedWasSelected || sender is not ListBoxItem { DataContext: FileEntry entry }) return;
        string[] selected = SelectedPaths();
        if (selected.Contains(entry.FullPath, StringComparer.OrdinalIgnoreCase)) _dragPaths = selected;
    }
    private void OnItemDoubleClick(object sender, MouseButtonEventArgs args)
    {
        if (_controller.Checking) return;
        if (args.ChangedButton != MouseButton.Left || sender is not ListBoxItem { DataContext: FileEntry entry } item) return;
        if (entry.IsDirectory) _controller.OpenChild(this, entry.FullPath, Bounds(item), ExpandDirection.Right, false); else _controller.OpenFile(entry.FullPath);
        args.Handled = true;
    }
    private void OnItemRightDown(object sender, MouseButtonEventArgs args)
    {
        if (_controller.Checking || _controller.Busy || _controller.GestureArmed) { args.Handled = true; return; }
        if (sender is not ListBoxItem { DataContext: FileEntry entry } item) return;
        if (!item.IsSelected) { _list.SelectedItems.Clear(); item.IsSelected = true; }
        var menu = new ContextMenu();
        void Add(string title, Action action) { var command = new MenuItem { Header = title }; command.Click += (_, _) => action(); menu.Items.Add(command); }
        Add("打开", () => { if (entry.IsDirectory) _controller.OpenChild(this, entry.FullPath, Bounds(item), ExpandDirection.Right, false); else _controller.OpenFile(entry.FullPath); });
        if (entry.IsDirectory)
        {
            var direction = new MenuItem { Header = "选择展开方向" }; menu.Items.Add(direction);
            foreach (var value in Enum.GetValues<ExpandDirection>())
            {
                var choice = new MenuItem { Header = BrowserController.DirectionName(value) };
                choice.Click += (_, _) => _controller.OpenChild(this, entry.FullPath, Bounds(item), value, true); direction.Items.Add(choice);
            }
        }
        menu.Items.Add(new Separator());
        Add("复制    Ctrl+C", () => Copy(false)); Add("剪切    Ctrl+X", () => Copy(true));
        Add("粘贴    Ctrl+V", () => _ = PasteAsync(entry.IsDirectory ? entry.FullPath : State.Path));
        Add("重命名    F2", () => _ = RenameAsync(entry));
        Add("移到回收站    Delete", () => _ = DeleteAsync());
        AddUndo(menu);
        menu.Items.Add(new Separator());
        Add("复制路径", () => Clipboard.SetText(entry.FullPath));
        Add("在资源管理器中显示", () => _controller.ShowInExplorer(entry.FullPath, true));
        Add("更多系统操作…", () => _controller.SystemMenu(this, SelectedPaths(), verb =>
        {
            Action? action = verb switch
            {
                "copy" => () => Copy(false), "cut" => () => Copy(true), "delete" => () => _ = DeleteAsync(),
                "paste" => () => _ = PasteAsync(entry.IsDirectory ? entry.FullPath : State.Path),
                "rename" => () => _ = RenameAsync(entry),
                "open" => () => { if (entry.IsDirectory) _controller.OpenChild(this, entry.FullPath, Bounds(item), ExpandDirection.Right, false); else _controller.OpenFile(entry.FullPath); },
                _ => null
            };
            if (action == null) return false;
            Dispatcher.BeginInvoke(action); return true;
        }));
        TrackMenu(menu); item.ContextMenu = menu;
    }
    private ContextMenu BackgroundMenu()
    {
        var menu = new ContextMenu();
        void Add(string label, Action action) { var item = new MenuItem { Header = label }; item.Click += (_, _) => action(); menu.Items.Add(item); }
        Add("新建文件夹", () => _ = NewFolderAsync()); Add("粘贴    Ctrl+V", () => _ = PasteAsync(State.Path));
        AddUndo(menu);
        Add("在资源管理器中打开此文件夹", () => _controller.ShowInExplorer(State.Path, false));
        menu.Items.Add(new Separator());
        var sort = new MenuItem { Header = "排序方式" }; menu.Items.Add(sort);
        foreach (var (key, label) in new[] { ("Manual", "手动顺序"), ("Name", "文件名"), ("Modified", "修改时间"), ("Type", "文件类型"), ("Size", "文件大小") })
        {
            var choice = new MenuItem { Header = label, IsCheckable = true, IsChecked = _preferences.SortBy == key, Tag = key };
            choice.Click += (_, _) => _controller.ChangeFolderSort(this, sortBy: key); sort.Items.Add(choice);
        }
        var reverse = new MenuItem { Header = "降序", IsCheckable = true, IsChecked = _preferences.SortDescending };
        reverse.Click += (_, _) => _controller.ChangeFolderSort(this, descending: reverse.IsChecked); sort.Items.Add(reverse);
        menu.Opened += (_, _) => { bool manual = _preferences.ManualOrders.ContainsKey(ManualOrder.Key(State.Path)); foreach (var item in sort.Items.OfType<MenuItem>()) if (item.Tag is string key) item.IsChecked = manual ? key == "Manual" : _preferences.SortBy == key; reverse.IsChecked = !manual && _preferences.SortDescending; reverse.IsEnabled = !manual; };
        TrackMenu(menu); return menu;
    }
    private void AddUndo(ContextMenu menu)
    {
        var undo = new MenuItem { Header = "撤销    Ctrl+Z", ToolTip = "撤销本组中的上一次操作；关闭整组会清空记录" };
        undo.Click += (_, _) => _ = _controller.UndoAsync(this);
        menu.Opened += (_, _) => undo.IsEnabled = _controller.CanUndo;
        menu.Items.Add(undo);
    }
    private void TrackMenu(ContextMenu menu) { menu.Opened += (_, _) => _controller.MenuOpened(); menu.Closed += (_, _) => _controller.MenuClosed(); }
    private async void OnKeyDown(object sender, KeyEventArgs args)
    {
        if (_controller.Checking || _controller.Busy || _controller.Dragging || _controller.GestureArmed) return;
        bool control = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (control)
        {
            switch (args.Key)
            {
                case Key.A: _list.SelectAll(); args.Handled = true; return;
                case Key.C: Copy(false); args.Handled = true; return;
                case Key.X: Copy(true); args.Handled = true; return;
                case Key.V: args.Handled = true; await PasteAsync(State.Path); return;
                case Key.Z: args.Handled = true; await _controller.UndoAsync(this); return;
                case Key.N when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift): args.Handled = true; await NewFolderAsync(); return;
            }
        }
        if (args.Key == Key.Delete) { args.Handled = true; await DeleteAsync(); return; }
        if (args.Key == Key.F2 && _list.SelectedItems.Count == 1 && _list.SelectedItem is FileEntry rename) { args.Handled = true; await RenameAsync(rename); return; }
        if (args.Key == Key.Enter && _list.SelectedItem is FileEntry entry)
        {
            args.Handled = true;
            if (entry.IsDirectory) { _list.ScrollIntoView(entry); _list.UpdateLayout(); if (_list.ItemContainerGenerator.ContainerFromItem(entry) is ListBoxItem item) await _controller.OpenChildFromKeyboardAsync(this, entry.FullPath, Bounds(item)); }
            else _controller.OpenFile(entry.FullPath);
        }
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
    private Task RenameAsync(FileEntry entry)
    {
        string? name = _controller.AskName(this, "重命名", entry.Name, !entry.IsDirectory);
        return name == null || _closed || name == entry.Name ? Task.CompletedTask : _controller.OperateAsync([new(FileAction.Rename, entry.FullPath, Name: name)], this);
    }
    private Task NewFolderAsync()
    {
        string suggestion = "新建文件夹";
        for (int index = 2; FileOperations.Exists(Path.Combine(State.Path, suggestion)); index++) suggestion = $"新建文件夹 ({index})";
        string? name = _controller.AskName(this, "新建文件夹", suggestion);
        return name == null || _closed ? Task.CompletedTask : _controller.OperateAsync([new(FileAction.NewFolder, State.Path, Name: name)], this);
    }
    private void OnDragOver(object sender, DragEventArgs args)
    {
        bool copy = args.KeyStates.HasFlag(DragDropKeyStates.ControlKey);
        var preferred = copy ? DragDropEffects.Copy : DragDropEffects.Move;
        _dropPaths ??= TransferFormats.DropPaths(args.Data);
        var position = ResolveDrop(args.GetPosition(_list), _dropPaths);
        string target = position.Target;
        _dropAllowed = TransferFormats.CanDrop(_dropPaths, target, copy, position.Placement != null) && AccessPolicy.Allows(target) && Directory.Exists(target) && (!_preferences.TestOnly || _dropPaths.All(path => FileOperations.IsInside(path, Paths.DemoRoot)));
        args.Effects = !_controller.Busy && _dropAllowed && args.AllowedEffects.HasFlag(preferred) ? preferred : DragDropEffects.None;
        bool valid = args.Effects != DragDropEffects.None;
        SetDropFeedback(valid ? position.Folder : null, valid && position.Placement == null);
        ShowInsertion(valid ? position.Start : null, position.End);
        args.Handled = true;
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
            if (entry.IsDirectory && center) return new(entry.FullPath, null, item, null, default);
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
        _card.BorderBrush = valid && target == null ? Palette.Accent : Palette.Border;
    }
    private void ClearDropFeedback()
    {
        SetDropFeedback(null, false); ShowInsertion(null, default); _dropPaths = null;
    }
    private async void OnDragMove(object sender, MouseEventArgs args)
    {
        if (args.LeftButton != MouseButtonState.Pressed) { _dragStart = null; _dragPaths = null; RefreshHoverAtCursor(); return; }
        if (_controller.GestureArmed) { args.Handled = true; return; }
        if (_controller.Busy || _controller.Checking || _dragStart is not Point start) return;
        Point current = args.GetPosition(_list);
        if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStart = null; _controller.CancelNormalHold();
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
        _desktopDrop = null; _controller.BeginDrag(); DragDropEffects result = DragDropEffects.None;
        try { result = DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy | DragDropEffects.Move); }
        catch (Exception error) { Paths.Log("Drag out: " + error); }
        finally { _controller.EndDrag(); }
        if (_desktopDrop is { } drop) await _controller.OperateAsync(paths.Select(path => new ShellRequest(drop.Copy ? FileAction.Copy : FileAction.Move, path, drop.Target)).ToArray(), this);
        else if (!_controller.OwnDropReceived && TransferFormats.CompletedExternalDrop(data, result)) _controller.HideForExternalActivity();
    }
    private void RefreshHoverAtCursor()
    {
        if (_closed || _retiring || !IsVisible || Mouse.LeftButton == MouseButtonState.Pressed) return;
        var hit = _list.InputHitTest(Mouse.GetPosition(_list)) as DependencyObject;
        if (hit != null && ItemsControl.ContainerFromElement(_list, hit) is ListBoxItem { DataContext: FileEntry { IsDirectory: true } entry } item)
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
        var comparer = new FileEntryComparer(_preferences, State.Path);
        try
        {
            var entries = await Task.Run(() => Directory.EnumerateFileSystemEntries(State.Path, "*", new EnumerationOptions { IgnoreInaccessible = false, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System, RecurseSubdirectories = false })
                .Select(path =>
                {
                    token.ThrowIfCancellationRequested();
                    if (_controller.Checking && CheckReadDelayMilliseconds > 0 && token.WaitHandle.WaitOne(CheckReadDelayMilliseconds)) token.ThrowIfCancellationRequested();
                    try
                    {
                        var attributes = File.GetAttributes(path);
                        bool directory = (attributes & FileAttributes.Directory) != 0;
                        FileSystemInfo info = directory ? new DirectoryInfo(path) : new FileInfo(path);
                        return new FileEntry(path, Path.GetFileName(path), directory, ShellIcons.For(path, directory), info.LastWriteTimeUtc, info is FileInfo file ? file.Length : 0);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
                }).OfType<FileEntry>().OrderBy(entry => entry, Comparer<FileEntry>.Create((first, second) => { token.ThrowIfCancellationRequested(); return comparer.Compare(first, second); })).ToList(), token);
            if (_closed || _retiring) return;
            if (_controller.InteractionPaused && _list.ItemsSource != null) { _refreshPending = true; return; }
            // Reads can be slow. Use the latest visible selection and scroll, rather than the snapshot from read start.
            if (!_selectionOverride) CaptureState();
            string[] selected = State.SelectedPaths; double offset = State.ScrollOffset;
            _applyingEntries = true;
            try
            {
                _list.ItemsSource = entries; EntryCount = entries.Count;
                foreach (var entry in entries.Where(entry => selected.Contains(entry.FullPath, StringComparer.OrdinalIgnoreCase))) _list.SelectedItems.Add(entry);
            }
            finally { _applyingEntries = false; _selectionOverride = false; }
            double body = _preferences.Grid ? Math.Max(1, Math.Ceiling(entries.Count / (double)_preferences.GridColumns)) * 70 : Math.Max(1, entries.Count) * 34;
            _naturalHeight = Math.Min(_preferences.PanelMaxHeight, HeaderHeight + body + 14) + 2 * ShadowMargin;
            Height = _naturalHeight;
            UpdateCount();
            await Dispatcher.InvokeAsync(() => { _list.UpdateLayout(); FindScroll()?.ScrollToVerticalOffset(offset); UpdateBranchHighlight(); }, DispatcherPriority.Loaded);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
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
        catch (Exception error) { if (!_closed) _count.Text = "暂时无法读取此目录"; Paths.Log("Read folder: " + error.Message); }
        finally { _loading = false; _readCancellation = null; _readFinished.TrySetResult(); if (!_selectionOverride) CaptureState(); if (_refreshPending && !_controller.InteractionPaused) QueueRefresh(); }
    }
    private void UpdateCount()
    {
        int selected = _list.SelectedItems.Count;
        _count.Text = EntryCount == 0 ? "空文件夹" : selected == 0 ? $"{EntryCount} 个项目" : $"{EntryCount} 个项目 · 已选 {selected} 项";
    }
    internal void RememberKeyboardFocus() { if (IsActive && _list.IsKeyboardFocusWithin) _restoreKeyboardFocus = true; }
    internal void FocusForKeyboard()
    {
        if (_list.Items.Count == 0) { _list.Focus(); return; }
        var entry = _list.SelectedItem ?? _list.Items[0];
        if (_list.SelectedItem == null) _list.SelectedItem = entry;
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
        var entry = _list.Items.OfType<FileEntry>().FirstOrDefault(item => FileOperations.Same(item.FullPath, path));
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
    internal ScreenRect ScreenBounds => new(Left * Native.Scale, Top * Native.Scale, Width * Native.Scale, Height * Native.Scale);
    internal ScreenRect CardBounds => Bounds(_card);
    internal void EnsureEntryVisible(string path)
    {
        var entry = _list.Items.OfType<FileEntry>().FirstOrDefault(entry => FileOperations.Same(entry.FullPath, path));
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
        var entry = _list.Items.OfType<FileEntry>().FirstOrDefault(entry => string.Equals(entry.FullPath, path, StringComparison.OrdinalIgnoreCase)); return entry != null && _list.ItemContainerGenerator.ContainerFromItem(entry) is ListBoxItem item && PresentationSource.FromVisual(item) != null ? Bounds(item) : null;
    }
    internal bool BranchHighlighted(string path) => _list.ItemContainerGenerator.ContainerFromItem(_list.Items.OfType<FileEntry>().FirstOrDefault(entry => FileOperations.Same(entry.FullPath, path))!) is ListBoxItem item && BranchVisual.GetIsActive(item);
    internal void SetCheckSelection(string path, double offset)
    {
        _list.SelectedItems.Clear();
        var entry = _list.Items.OfType<FileEntry>().FirstOrDefault(item => FileOperations.Same(item.FullPath, path));
        if (entry != null) _list.SelectedItem = entry;
        FindScroll()?.ScrollToVerticalOffset(offset); _list.UpdateLayout(); CaptureState();
    }
    internal ScreenSize LayoutSize => new((_preferences.PanelWidth + 2 * ShadowMargin) * Native.Scale, _naturalHeight * Native.Scale);
    internal void Place(ScreenRect rect, ExpandDirection? direction = null) { if (direction != null) ActualDirection = direction.Value; Width = rect.Width / Native.Scale; Height = rect.Height / Native.Scale; Left = rect.X / Native.Scale; Top = rect.Y / Native.Scale; }
    internal void Reveal(ExpandDirection direction)
    {
        int version = ++_animationVersion; BeginAnimation(OpacityProperty, null); Opacity = 0; Show();
        if (_controller.Checking) Native.SendToBack(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        ResumeRefresh();
        _ = RevealWhenReady(version, direction);
    }
    private async Task RevealWhenReady(int version, ExpandDirection direction)
    {
        await Ready; if (_closed || _retiring || version != _animationVersion) return;
        direction = ActualDirection;
        if (!_preferences.Animations || !SystemParameters.ClientAreaAnimation) { Opacity = 1; return; }
        double x = direction == ExpandDirection.Right ? -8 : direction == ExpandDirection.Left ? 8 : 0;
        double y = direction == ExpandDirection.Down ? -8 : direction == ExpandDirection.Up ? 8 : 0;
        var duration = TimeSpan.FromMilliseconds(_preferences.AnimationMilliseconds); var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration));
        _slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(x, 0, duration) { EasingFunction = ease });
        _slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, 0, duration) { EasingFunction = ease });
    }
    internal void HideForFile() { ++_animationVersion; Hide(); }
    internal void Retire(bool immediate = false)
    {
        if (_closed || _retiring) return;
        _retiring = true; ++_animationVersion; IsHitTestVisible = false; _readCancellation?.Cancel(); _watcher?.Dispose(); _refreshTimer.Stop();
        if (immediate || !IsVisible || !_preferences.Animations) { Close(); return; }
        var fade = new DoubleAnimation(0, TimeSpan.FromMilliseconds(90)); fade.Completed += (_, _) => { if (!_closed) Close(); }; BeginAnimation(OpacityProperty, fade);
    }
}
