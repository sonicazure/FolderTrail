using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FolderTrail;

internal sealed class LauncherWindow : Window
{
    private readonly BrowserController _controller;
    private readonly Action _exit;
    private readonly bool _checkMode;
    private readonly BitmapFrame _brandIcon;
    private Preferences _preferences;

    private readonly ComboBox _view = new(), _theme = new(), _language = new(), _gestureStyle = new(), _gestureTone = new(), _desktopTrigger = new();
    private readonly GestureVisualCanvas _gesturePreview;
    private readonly CheckBox _animations = new(), _startMinimized = new(), _autoStart = new();
    private readonly CheckBox _gestures = new(), _globalRecall = new();
    private readonly Slider _hoverSlider = new() { Minimum = 100, Maximum = 1500, TickFrequency = 50, IsSnapToTickEnabled = true, SmallChange = 50, LargeChange = 100 };
    private readonly Slider _autoHideSlider = new() { Minimum = 0, Maximum = 28, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 2 };
    private readonly Slider _holdSlider = new() { Minimum = 120, Maximum = 1200, TickFrequency = 20, IsSnapToTickEnabled = true, SmallChange = 20, LargeChange = 100 };
    private readonly Slider _pinnedPreviewSlider = new() { Minimum = 0, Maximum = 10, TickFrequency = 1, IsSnapToTickEnabled = true, SmallChange = 1, LargeChange = 2 };
    private readonly TextBlock _hoverValue = new(), _autoHideValue = new(), _holdValue = new(), _pinnedPreviewValue = new();

    private RadioButton[] _tabs = [];
    private UIElement[] _pages = [];
    private int _currentTab;
    private bool _gestureActive;
    private ScrollViewer _scroll = null!;
    private readonly System.Windows.Shapes.Ellipse _statusDot = new() { Width = 7, Height = 7, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0) };
    private readonly TextBlock _modeText = new();
    private readonly TextBlock _status = new();
    private Button _defaultsButton = null!;
    private Button _quitButton = null!;
    private readonly DispatcherTimer _saveDebounce = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private bool _filling;

    internal LauncherWindow(BrowserController controller, Preferences preferences, Action exit, bool checkMode = false)
    {
        _controller = controller;
        _exit = exit;
        _preferences = preferences;
        _checkMode = checkMode;
        _gesturePreview = new GestureVisualCanvas(preferences.GestureStyle, preferences.GestureTone, demoMode: !checkMode, showFolderEmblem: true)
        {
            Width = 148,
            Height = 122
        };
        _gesturePreview.SetAnchorRadius(24);
        if (checkMode)
        {
            // Render a crisp mid-pull frame during automated visual snapshot exports.
            _gesturePreview.SetUnifiedTarget(34, 0, 0.90, 0, FolderTrail.Core.ExpandDirection.Right, snap: true);
        }
        _controller.PreferencesChanged += OnPreferencesChanged;
        _controller.StatusChanged += OnStatus;
        _controller.GestureActivityChanged += OnGestureActivityChanged;

        var iconUri = new Uri("pack://application:,,,/Assets/FolderTrail.ico");
        Icon = BitmapFrame.Create(iconUri);
        _brandIcon = BitmapDecoder.Create(iconUri, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames.OrderByDescending(frame => frame.PixelWidth).First();
        var cursor = Native.Cursor();
        var work = Native.WorkArea(cursor);
        double scale = Native.ScaleForPoint(cursor);
        Width = Math.Min(592, work.Width / scale - 32);
        Height = Math.Min(696, work.Height / scale - 40);
        MinWidth = Math.Min(520, Width);
        MinHeight = Math.Min(520, Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Canvas;
        Foreground = Palette.Foreground;
        FontFamily = Typography.Ui;
        FontSize = 13;
        Typography.Apply(this);
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        LauncherStyles.Apply(this);

        BuildVisualTree();

        // Bind instant-apply events once on the persistent controls.
        Fill(preferences);
        UpdateStatusBadge();
        SetStatus(I18n.T("settings.status.ready"));

        _view.SelectionChanged += (_, _) => CommitPreferenceChange();
        _theme.SelectionChanged += (_, _) => CommitPreferenceChange();
        _language.SelectionChanged += (_, _) => CommitPreferenceChange();
        _gestureStyle.SelectionChanged += (_, _) => { SyncGesturePreview(); CommitPreferenceChange(); };
        _gestureTone.SelectionChanged += (_, _) => { SyncGesturePreview(); CommitPreferenceChange(); };
        _desktopTrigger.SelectionChanged += (_, _) => CommitPreferenceChange();

        foreach (var toggle in new[] { _animations, _startMinimized, _gestures, _globalRecall })
        {
            toggle.Checked += (_, _) => CommitPreferenceChange();
            toggle.Unchecked += (_, _) => CommitPreferenceChange();
        }

        _autoStart.Checked += (_, _) => ApplyAutoStart(true);
        _autoStart.Unchecked += (_, _) => ApplyAutoStart(false);

        _saveDebounce.Tick += (_, _) => { _saveDebounce.Stop(); CommitPreferenceChange(); };
        _hoverSlider.ValueChanged += (_, _) =>
        {
            _hoverValue.Text = $"{(int)Math.Round(_hoverSlider.Value)} ms";
            if (!_filling) { _saveDebounce.Stop(); _saveDebounce.Start(); }
        };
        _autoHideSlider.ValueChanged += (_, _) =>
        {
            int ms = AutoHideFromStep((int)Math.Round(_autoHideSlider.Value));
            _autoHideValue.Text = ms <= 0 ? I18n.T("settings.autoHide.off") : $"{ms} ms";
            if (!_filling) { _saveDebounce.Stop(); _saveDebounce.Start(); }
        };
        _holdSlider.ValueChanged += (_, _) =>
        {
            _holdValue.Text = $"{(int)Math.Round(_holdSlider.Value)} ms";
            if (!_filling) { _saveDebounce.Stop(); _saveDebounce.Start(); }
        };
        _pinnedPreviewSlider.ValueChanged += (_, _) =>
        {
            int limit = (int)Math.Round(_pinnedPreviewSlider.Value);
            _pinnedPreviewValue.Text = limit <= 0 ? I18n.T("settings.pinnedPreview.off") : I18n.F("settings.pinnedPreview.count", limit);
            if (!_filling) { _saveDebounce.Stop(); _saveDebounce.Start(); }
        };

        SourceInitialized += (_, _) => Native.DarkTitle(new WindowInteropHelper(this).Handle, Palette.Dark);
        Palette.Changed += ThemeChanged;
        I18n.Changed += OnLanguageChanged;
        IsVisibleChanged += (_, _) => UpdatePreviewLoopState();
        StateChanged += (_, _) => UpdatePreviewLoopState();
        Closed += (_, _) =>
        {
            _gesturePreview.StopLoop();
            _saveDebounce.Stop();
            Palette.Changed -= ThemeChanged;
            I18n.Changed -= OnLanguageChanged;
            _controller.StatusChanged -= OnStatus;
            _controller.PreferencesChanged -= OnPreferencesChanged;
            _controller.GestureActivityChanged -= OnGestureActivityChanged;
        };
        Closing += (_, args) =>
        {
            if (!Application.Current.Dispatcher.HasShutdownStarted)
            {
                MarkFirstRunCompleted();
                args.Cancel = true;
                Hide();
            }
        };
    }

    private void BuildVisualTree()
    {
        bool wasFilling = _filling;
        _filling = true;
        try
        {
            DetachReusableControls();
            Title = I18n.T("app.settingsTitle");

            var root = new Grid { Background = Palette.Canvas };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Brand header
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Nav bar
            root.RowDefinitions.Add(new RowDefinition());                           // Scrollable tab page
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Minimal footer

            // 1. Refined serif brand header
            var header = new Border
            {
                Padding = new Thickness(26, 22, 26, 14),
                Background = Palette.Canvas
            };
            var brandRow = new DockPanel();

            var badgeContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            badgeContent.Children.Add(_statusDot);
            _modeText.FontSize = 11;
            _modeText.Foreground = Palette.Foreground;
            badgeContent.Children.Add(_modeText);
            var badge = new Border
            {
                Background = Palette.Header,
                BorderBrush = Palette.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(11, 5, 11, 5),
                VerticalAlignment = VerticalAlignment.Center,
                Child = badgeContent
            };
            DockPanel.SetDock(badge, Dock.Right);
            brandRow.Children.Add(badge);

            var logo = new Border
            {
                Background = Palette.Header,
                BorderBrush = Palette.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(11),
                Width = 44,
                Height = 44,
                Padding = new Thickness(7),
                Child = new Image { Source = _brandIcon }
            };
            RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
            DockPanel.SetDock(logo, Dock.Left);
            brandRow.Children.Add(logo);

            var titleBlock = new StackPanel { Margin = new Thickness(13, -1, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            var titleLine = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
            titleLine.Children.Add(new TextBlock
            {
                Text = I18n.T("app.brandTitle"),
                FontFamily = I18n.IsChinese ? Typography.BrandSerif : Typography.Ui,
                FontSize = I18n.IsChinese ? 26 : 22,
                FontWeight = FontWeights.SemiBold,
                Foreground = Palette.Foreground
            });
            titleLine.Children.Add(new TextBlock
            {
                Text = I18n.F("app.brandSubtitle", Program.Version),
                FontSize = 11,
                Foreground = Palette.Muted,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(9, 0, 0, 4)
            });
            titleBlock.Children.Add(titleLine);
            titleBlock.Children.Add(new TextBlock
            {
                Text = I18n.T("app.tagline"),
                FontSize = 11.5,
                Foreground = Palette.Muted,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 2, 0, 0)
            });
            brandRow.Children.Add(titleBlock);
            header.Child = brandRow;
            root.Children.Add(header);

            // 2. Three-segment navigation bar
            var navBorder = new Border
            {
                BorderBrush = Palette.Border,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(26, 0, 26, 0),
                Background = Palette.Canvas
            };
            var navPanel = new StackPanel { Orientation = Orientation.Horizontal };
            var navStyle = (Style)Resources["FT.NavTab"];
            _tabs =
            [
                new RadioButton { Content = I18n.T("settings.tab.general"), GroupName = "FT.Nav", Style = navStyle, IsChecked = _currentTab == 0 },
                new RadioButton { Content = I18n.T("settings.tab.interaction"), GroupName = "FT.Nav", Style = navStyle, Margin = new Thickness(10, 0, 0, 0), IsChecked = _currentTab == 1 },
                new RadioButton { Content = I18n.T("settings.tab.shortcuts"), GroupName = "FT.Nav", Style = navStyle, Margin = new Thickness(10, 0, 0, 0), IsChecked = _currentTab == 2 }
            ];
            foreach (var tab in _tabs) navPanel.Children.Add(tab);
            navBorder.Child = navPanel;
            Grid.SetRow(navBorder, 1);
            root.Children.Add(navBorder);

            // 3. Tab pages inside one clean ScrollViewer
            _pages =
            [
                BuildGeneralPage(),
                BuildInteractionPage(),
                BuildShortcutsPage()
            ];
            var pageContainer = new Grid { Margin = new Thickness(26, 18, 22, 16) };
            for (int i = 0; i < _pages.Length; i++)
            {
                _pages[i].Visibility = i == _currentTab ? Visibility.Visible : Visibility.Collapsed;
                pageContainer.Children.Add(_pages[i]);
                int tabIndex = i;
                _tabs[i].Checked += (_, _) => ShowTabPage(tabIndex);
            }

            _scroll = new ScrollViewer
            {
                Content = pageContainer,
                Background = Palette.Canvas,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(0, 0, 4, 0)
            };
            _scroll.Resources.Add(typeof(ScrollBar), PanelStyles.Scrollbar());
            Grid.SetRow(_scroll, 2);
            root.Children.Add(_scroll);

            // 4. Minimal footer: instant-save status on left, Restore Defaults & Quit on right
            var footerBorder = new Border
            {
                Background = Palette.Header,
                BorderBrush = Palette.Border,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(26, 11, 26, 11)
            };
            var footerDock = new DockPanel();

            var footerActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _defaultsButton = new Button { Content = I18n.T("settings.footer.defaults"), MinWidth = 76, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
            _defaultsButton.Click += (_, _) => RestoreDefaults();
            _quitButton = new Button { Content = I18n.T("settings.footer.quit"), MinWidth = 76, Padding = new Thickness(13, 6, 13, 6) };
            _quitButton.Click += (_, _) => _exit();
            footerActions.Children.Add(_defaultsButton);
            footerActions.Children.Add(_quitButton);
            DockPanel.SetDock(footerActions, Dock.Right);
            footerDock.Children.Add(footerActions);

            _status.FontSize = 11.5;
            _status.Foreground = Palette.Muted;
            _status.VerticalAlignment = VerticalAlignment.Center;
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            _status.Margin = new Thickness(0, 0, 14, 0);
            footerDock.Children.Add(_status);
            footerBorder.Child = footerDock;
            Grid.SetRow(footerBorder, 3);
            root.Children.Add(footerBorder);

            Content = root;
        }
        finally
        {
            _filling = wasFilling;
        }
    }

    private void DetachReusableControls()
    {
        FrameworkElement[] reused =
        [
            _view, _theme, _language, _gestureStyle, _gestureTone, _desktopTrigger, _gesturePreview,
            _animations, _startMinimized, _autoStart, _gestures, _globalRecall,
            _hoverSlider, _autoHideSlider, _holdSlider, _pinnedPreviewSlider,
            _hoverValue, _autoHideValue, _holdValue, _pinnedPreviewValue,
            _statusDot, _modeText, _status
        ];
        foreach (var element in reused)
        {
            switch (element.Parent)
            {
                case Panel panel:
                    panel.Children.Remove(element);
                    break;
                case Decorator decorator:
                    decorator.Child = null;
                    break;
                case ContentControl content:
                    content.Content = null;
                    break;
            }
        }
    }

    private void OnLanguageChanged()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(OnLanguageChanged);
            return;
        }
        BuildVisualTree();
        Fill(_preferences);
        UpdateStatusBadge();
        SetStatus(I18n.T("settings.status.saved"));
        UpdatePreviewLoopState();
    }

    private StackPanel BuildGeneralPage()
    {
        var page = new StackPanel();

        var appearance = Card(page, I18n.T("settings.card.appearance"));
        _view.ItemsSource = new[] { I18n.T("settings.view.list"), I18n.T("settings.view.grid") };
        _theme.ItemsSource = new[] { I18n.T("settings.theme.system"), I18n.T("settings.theme.light"), I18n.T("settings.theme.dark") };
        _language.ItemsSource = I18n.BuildLanguageChoices();
        SettingRow(appearance, I18n.T("settings.view.title"), I18n.T("settings.view.desc"), _view, I18n.T("settings.view.title"), 186);
        SettingRow(appearance, I18n.T("settings.theme.title"), I18n.T("settings.theme.desc"), _theme, I18n.T("settings.theme.title"), 186);
        SettingRow(appearance, I18n.T("settings.language.title"), I18n.T("settings.language.desc"), _language, I18n.T("settings.language.title"), 186);
        SettingRow(appearance, I18n.T("settings.animations.title"), I18n.T("settings.animations.desc"), _animations, I18n.T("settings.animations.title"), 50, last: true);

        var background = Card(page, I18n.T("settings.card.desktop"), last: true);
        SettingRow(background, I18n.T("settings.startMinimized.title"), I18n.T("settings.startMinimized.desc"), _startMinimized, I18n.T("settings.startMinimized.title"), 50);
        SettingRow(background, I18n.T("settings.autoStart.title"), I18n.T("settings.autoStart.desc"), _autoStart, I18n.T("settings.autoStart.title"), 50, last: true);
        return page;
    }

    private StackPanel BuildInteractionPage()
    {
        var page = new StackPanel();

        var skin = Card(page, I18n.T("settings.card.skin"));
        _gestureStyle.ItemsSource = GestureSkins.StyleLabels();
        _gestureTone.ItemsSource = GestureSkins.ToneLabels();
        var skinLayout = new Grid();
        skinLayout.ColumnDefinitions.Add(new ColumnDefinition());
        skinLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        skinLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(154) });

        var skinControls = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        SettingRow(skinControls, I18n.T("settings.gestureStyle.title"), I18n.T("settings.gestureStyle.desc"), _gestureStyle, I18n.T("settings.gestureStyle.title"), 142);
        SettingRow(skinControls, I18n.T("settings.gestureTone.title"), I18n.T("settings.gestureTone.desc"), _gestureTone, I18n.T("settings.gestureTone.title"), 142, last: true);
        skinLayout.Children.Add(skinControls);

        var previewStage = new Border
        {
            Background = Palette.Canvas,
            BorderBrush = Palette.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _gesturePreview
        };
        Grid.SetColumn(previewStage, 2);
        skinLayout.Children.Add(previewStage);
        skin.Children.Add(skinLayout);

        var trigger = Card(page, I18n.T("settings.card.trigger"));
        _desktopTrigger.ItemsSource = new[]
        {
            I18n.T("settings.desktopTrigger.right"),
            I18n.T("settings.desktopTrigger.middle"),
            I18n.T("settings.desktopTrigger.both")
        };
        SettingRow(trigger, I18n.T("settings.desktopTrigger.title"), I18n.T("settings.desktopTrigger.desc"), _desktopTrigger, I18n.T("settings.desktopTrigger.title"), 196);
        SettingRow(trigger, I18n.T("settings.hover.title"), I18n.T("settings.hover.desc"), SliderRow(_hoverSlider, _hoverValue, I18n.T("settings.hover.title")), I18n.T("settings.hover.title"), 200);
        SettingRow(trigger, I18n.T("settings.autoHide.title"), I18n.T("settings.autoHide.desc"), SliderRow(_autoHideSlider, _autoHideValue, I18n.T("settings.autoHide.title")), I18n.T("settings.autoHide.title"), 200);
        SettingRow(trigger, I18n.T("settings.panelGesture.title"), I18n.T("settings.panelGesture.desc"), _gestures, I18n.T("settings.panelGesture.title"), 50);
        SettingRow(trigger, I18n.T("settings.hold.title"), I18n.T("settings.hold.desc"), SliderRow(_holdSlider, _holdValue, I18n.T("settings.hold.title")), I18n.T("settings.hold.title"), 200, last: true);

        var preview = Card(page, I18n.T("settings.card.preview"));
        SettingRow(preview, I18n.T("settings.pinnedPreview.title"), I18n.T("settings.pinnedPreview.desc"), SliderRow(_pinnedPreviewSlider, _pinnedPreviewValue, I18n.T("settings.pinnedPreview.title")), I18n.T("settings.pinnedPreview.title"), 200, last: true);

        var recall = Card(page, I18n.T("settings.card.recall"), last: true);
        SettingRow(recall, I18n.T("settings.globalRecall.title"), I18n.T("settings.globalRecall.desc"), _globalRecall, I18n.T("settings.globalRecall.title"), 50, last: true);

        return page;
    }

    private StackPanel BuildShortcutsPage()
    {
        var page = new StackPanel();

        var browse = Card(page, I18n.T("shortcuts.card.browse"));
        ShortcutRow(browse, I18n.T("shortcuts.key.backspace"), I18n.T("shortcuts.desc.backspace"));
        ShortcutRow(browse, I18n.T("shortcuts.key.quickPreview"), I18n.T("shortcuts.desc.quickPreview"));
        ShortcutRow(browse, I18n.T("shortcuts.key.typeFilter"), I18n.T("shortcuts.desc.typeFilter"));
        ShortcutRow(browse, I18n.T("shortcuts.key.pin"), I18n.T("shortcuts.desc.pin"));
        ShortcutRow(browse, I18n.T("shortcuts.key.recall"), I18n.T("shortcuts.desc.recall"), last: true);

        var dir = Card(page, I18n.T("shortcuts.card.direction"));
        ShortcutRow(dir, I18n.T("shortcuts.key.desktopDrag"), I18n.T("shortcuts.desc.desktopDrag"));
        ShortcutRow(dir, I18n.T("shortcuts.key.dragHeader"), I18n.T("shortcuts.desc.dragHeader"));
        ShortcutRow(dir, I18n.T("shortcuts.key.altArrow"), I18n.T("shortcuts.desc.altArrow"), last: true);

        var files = Card(page, I18n.T("shortcuts.card.files"), last: true);
        ShortcutRow(files, I18n.T("shortcuts.key.open"), I18n.T("shortcuts.desc.open"));
        ShortcutRow(files, I18n.T("shortcuts.key.rename"), I18n.T("shortcuts.desc.rename"));
        ShortcutRow(files, I18n.T("shortcuts.key.deleteUndo"), I18n.T("shortcuts.desc.deleteUndo"));
        ShortcutRow(files, I18n.T("shortcuts.key.esc"), I18n.T("shortcuts.desc.esc"), last: true);

        return page;
    }

    private static StackPanel Card(Panel parent, string title, bool last = false)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 13.5,
            FontWeight = Typography.HeadingWeight,
            Foreground = Palette.Foreground,
            Margin = new Thickness(0, 0, 0, 14)
        });
        parent.Children.Add(new Border
        {
            Child = content,
            Background = Palette.Background,
            BorderBrush = Palette.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(18, 15, 18, 15),
            Margin = new Thickness(0, 0, 0, last ? 0 : 12)
        });
        return content;
    }

    private static void SettingRow(Panel parent, string title, string description, FrameworkElement control, string accessibleName, double controlWidth, bool last = false)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, last ? 0 : 14) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(controlWidth) });

        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = title, FontSize = 13, FontWeight = Typography.HeadingWeight, Foreground = Palette.Foreground, TextWrapping = TextWrapping.Wrap });
        label.Children.Add(new TextBlock { Text = description, FontSize = 11, Foreground = Palette.Muted, TextWrapping = TextWrapping.Wrap, LineHeight = 16.5, Margin = new Thickness(0, 3, 0, 0) });
        row.Children.Add(label);

        control.VerticalAlignment = VerticalAlignment.Center;
        control.HorizontalAlignment = control is CheckBox ? HorizontalAlignment.Right : HorizontalAlignment.Stretch;
        AutomationProperties.SetName(control, accessibleName);
        Grid.SetColumn(control, 2);
        row.Children.Add(control);
        parent.Children.Add(row);
    }

    private static FrameworkElement SliderRow(Slider slider, TextBlock readout, string name)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(68) });
        AutomationProperties.SetName(slider, name);
        slider.VerticalAlignment = VerticalAlignment.Center;
        readout.FontFamily = Typography.Mono;
        readout.FontSize = 11.5;
        readout.Foreground = Palette.Muted;
        readout.HorizontalAlignment = HorizontalAlignment.Right;
        readout.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(slider);
        Grid.SetColumn(readout, 1);
        grid.Children.Add(readout);
        return grid;
    }

    private static void ShortcutRow(Panel parent, string keys, string description, bool last = false)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, last ? 0 : 10) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(172) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        var cap = new Border
        {
            Background = Palette.KeyCapFill,
            BorderBrush = Palette.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8, 3, 8, 3),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = keys, FontSize = 11, FontWeight = Typography.HeadingWeight, Foreground = Palette.Foreground }
        };
        row.Children.Add(cap);
        var desc = new TextBlock { Text = description, FontSize = 11.5, Foreground = Palette.Muted, TextWrapping = TextWrapping.Wrap, LineHeight = 17, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(desc, 2);
        row.Children.Add(desc);
        parent.Children.Add(row);
    }

    private static int GestureStyleIndex(string key) => Math.Max(0, Array.FindIndex(GestureSkins.Styles, item => item.Key == key));
    private static string GestureStyleFromIndex(int index) => index >= 0 && index < GestureSkins.Styles.Length ? GestureSkins.Styles[index].Key : "OrbitalArc";
    private static int GestureToneIndex(string key) => Math.Max(0, Array.FindIndex(GestureSkins.Tones, item => item.Key == key));
    private static string GestureToneFromIndex(int index) => index >= 0 && index < GestureSkins.Tones.Length ? GestureSkins.Tones[index].Key : "Aqua";
    private static int DesktopTriggerIndex(string key) => key == "Middle" ? 1 : key == "Both" ? 2 : 0;
    private static string DesktopTriggerFromIndex(int index) => index == 1 ? "Middle" : index == 2 ? "Both" : "RightDrag";
    private static int AutoHideFromStep(int step) => step <= 0 ? 0 : Math.Clamp(200 + step * 100, 300, 3000);
    private static int StepFromAutoHide(int ms) => ms <= 0 ? 0 : Math.Clamp((int)Math.Round((ms - 200) / 100.0), 1, 28);

    private void OnGestureActivityChanged(bool active)
    {
        _gestureActive = active;
        UpdatePreviewLoopState();
    }

    private void UpdatePreviewLoopState()
    {
        if (_checkMode) return;
        bool shouldRun = IsVisible && WindowState != WindowState.Minimized && _currentTab == 1 && !_gestureActive;
        if (shouldRun) _gesturePreview.StartLoop();
        else _gesturePreview.StopLoop();
    }

    private void SyncGesturePreview()
    {
        _gesturePreview.SetSkin(GestureStyleFromIndex(_gestureStyle.SelectedIndex), GestureToneFromIndex(_gestureTone.SelectedIndex));
    }

    internal void SelectTab(int index)
    {
        if (index < 0 || index >= _tabs.Length) return;
        _tabs[index].IsChecked = true;
        ShowTabPage(index);
    }

    private void ShowTabPage(int index)
    {
        _currentTab = index;
        for (int i = 0; i < _pages.Length; i++)
            _pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        _scroll.ScrollToTop();
        UpdatePreviewLoopState();
    }

    private void Fill(Preferences value)
    {
        _filling = true;
        _view.SelectedIndex = value.Grid ? 1 : 0;
        _theme.SelectedIndex = value.Theme == "Light" ? 1 : value.Theme == "Dark" ? 2 : 0;
        _language.SelectedIndex = I18n.LanguageIndex(value.Language);
        _animations.IsChecked = value.Animations;
        _startMinimized.IsChecked = value.StartMinimized;
        _autoStart.IsChecked = !_checkMode && StartupManager.IsEnabled();

        _hoverSlider.Value = Math.Clamp(value.HoverMilliseconds, _hoverSlider.Minimum, _hoverSlider.Maximum);
        _hoverValue.Text = $"{(int)Math.Round(_hoverSlider.Value)} ms";
        _autoHideSlider.Value = StepFromAutoHide(value.AutoHideMilliseconds);
        _autoHideValue.Text = value.AutoHideMilliseconds <= 0 ? I18n.T("settings.autoHide.off") : $"{value.AutoHideMilliseconds} ms";
        _gestureStyle.SelectedIndex = GestureStyleIndex(value.GestureStyle);
        _gestureTone.SelectedIndex = GestureToneIndex(value.GestureTone);
        _desktopTrigger.SelectedIndex = DesktopTriggerIndex(value.DesktopTrigger);
        _gesturePreview.SetSkin(value.GestureStyle, value.GestureTone);
        _gestures.IsChecked = value.DirectionGestures;
        _holdSlider.Value = Math.Clamp(value.HoldMilliseconds, _holdSlider.Minimum, _holdSlider.Maximum);
        _holdValue.Text = $"{(int)Math.Round(_holdSlider.Value)} ms";
        _holdSlider.IsEnabled = value.DirectionGestures;
        _pinnedPreviewSlider.Value = Math.Clamp(value.MaxPinnedPreviews, _pinnedPreviewSlider.Minimum, _pinnedPreviewSlider.Maximum);
        _pinnedPreviewValue.Text = value.MaxPinnedPreviews <= 0 ? I18n.T("settings.pinnedPreview.off") : I18n.F("settings.pinnedPreview.count", value.MaxPinnedPreviews);

        _globalRecall.IsChecked = value.GlobalRecallEnabled;
        _filling = false;
    }

    private void CommitPreferenceChange()
    {
        if (_filling) return;
        _holdSlider.IsEnabled = _gestures.IsChecked == true;

        var draft = _preferences.Copy();
        draft.Grid = _view.SelectedIndex == 1;
        draft.Theme = _theme.SelectedIndex == 1 ? "Light" : _theme.SelectedIndex == 2 ? "Dark" : "System";
        draft.Language = I18n.LanguageFromIndex(_language.SelectedIndex);
        draft.Animations = _animations.IsChecked == true;
        draft.StartMinimized = _startMinimized.IsChecked == true;
        draft.HoverMilliseconds = (int)Math.Round(_hoverSlider.Value);
        draft.AutoHideMilliseconds = AutoHideFromStep((int)Math.Round(_autoHideSlider.Value));
        draft.GestureStyle = GestureStyleFromIndex(_gestureStyle.SelectedIndex);
        draft.GestureTone = GestureToneFromIndex(_gestureTone.SelectedIndex);
        draft.DesktopTrigger = DesktopTriggerFromIndex(_desktopTrigger.SelectedIndex);
        draft.DirectionGestures = _gestures.IsChecked == true;
        draft.HoldMilliseconds = (int)Math.Round(_holdSlider.Value);
        draft.MaxPinnedPreviews = (int)Math.Round(_pinnedPreviewSlider.Value);
        draft.GlobalRecallEnabled = _globalRecall.IsChecked == true;
        draft.GlobalRecallHotkey = "Alt+Space";

        if (_controller.InteractionPaused)
        {
            SetStatus(I18n.T("settings.status.busy"));
            return;
        }
        try
        {
            draft.Save();
            if (!_controller.Configure(draft))
            {
                SetStatus(I18n.T("settings.status.deferred"));
                return;
            }
            _preferences = draft;
            UpdateStatusBadge();
            SetStatus(I18n.T("settings.status.saved"));
        }
        catch (Exception error)
        {
            SetStatus(I18n.F("settings.status.saveFailed", error.Message), true);
        }
    }

    private void ApplyAutoStart(bool enabled)
    {
        if (_filling || _checkMode) return;
        var (ok, message) = StartupManager.SetEnabled(enabled);
        if (!ok)
        {
            _filling = true;
            _autoStart.IsChecked = StartupManager.IsEnabled();
            _filling = false;
        }
        SetStatus(message, !ok);
    }

    private void RestoreDefaults()
    {
        var fresh = new Preferences { FirstRunCompleted = _preferences.FirstRunCompleted };
        Fill(fresh);
        CommitPreferenceChange();
        SetStatus(I18n.T("settings.status.restored"));
    }

    private void MarkFirstRunCompleted()
    {
        if (_checkMode || _preferences.FirstRunCompleted) return;
        try
        {
            _preferences.FirstRunCompleted = true;
            _preferences.Save();
        }
        catch { }
    }

    internal void UpdateStatusBadge()
    {
        if (_controller.DesktopHoverPaused)
        {
            _modeText.Text = I18n.T("settings.badge.paused");
            _statusDot.Fill = Palette.Muted;
        }
        else
        {
            _modeText.Text = I18n.T("settings.badge.ready");
            _statusDot.Fill = Palette.Accent;
        }
    }

    private void OnStatus(string message) => SetStatus(message);
    private void OnPreferencesChanged(Preferences preferences) { _preferences = preferences; UpdateStatusBadge(); }
    private void SetStatus(string message, bool error = false) { _status.Text = message; _status.ToolTip = message; _status.Foreground = error ? Palette.Error : Palette.Muted; }
    private void ThemeChanged()
    {
        if (IsLoaded) Native.DarkTitle(new WindowInteropHelper(this).Handle, Palette.Dark);
        _gesturePreview.InvalidateVisual();
    }

    internal bool FooterFits => new[] { _defaultsButton, _quitButton }.All(button =>
    {
        var bounds = button.TransformToAncestor(this).TransformBounds(new Rect(button.RenderSize));
        return button.ActualWidth >= 70 && button.ActualHeight >= 30 && bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= ActualWidth && bounds.Bottom <= ActualHeight;
    });

    internal bool SettingsScrolls => _scroll.ViewportHeight > 120;

    internal async Task ExportPreviewAsync(string name, double scroll = 0)
    {
        _scroll.ScrollToVerticalOffset(scroll);
        UpdateLayout();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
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
}
