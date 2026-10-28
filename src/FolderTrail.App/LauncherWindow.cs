using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FolderTrail;

internal sealed class LauncherWindow : Window
{
    private readonly BrowserController _controller;
    private Preferences _preferences;
    private readonly TextBox _hover = new(), _hold = new();
    private readonly ComboBox _view = new(), _theme = new();
    private readonly CheckBox _gestures = new() { Content = "启用" }, _animations = new() { Content = "启用" }, _desktop = new() { Content = "启用" };
    private readonly Button _save = new() { Content = "保存设置", MinWidth = 128 };
    private readonly Button _quit;
    private readonly TextBlock _mode = new(), _dirtyHint = new(), _validation = new(), _status = new();
    private readonly ScrollViewer _scroll;
    private bool _filling;

    internal LauncherWindow(BrowserController controller, Preferences preferences, Action exit)
    {
        _controller = controller; _preferences = preferences;
        _controller.PreferencesChanged += OnPreferencesChanged;
        Closed += (_, _) => _controller.PreferencesChanged -= OnPreferencesChanged;
        Title = "径览 · 设置与测试";
        var iconUri = new Uri("pack://application:,,,/Assets/FolderTrail.ico");
        Icon = BitmapFrame.Create(iconUri);
        var brand = BitmapDecoder.Create(iconUri, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames.OrderByDescending(frame => frame.PixelWidth).First();
        var work = Native.WorkArea(Native.Cursor());
        Width = Math.Min(640, work.Width / Native.Scale - 32); Height = Math.Min(820, work.Height / Native.Scale - 40);
        MinWidth = Math.Min(560, Width); MinHeight = Math.Min(560, Height);
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Canvas; Foreground = Palette.Foreground;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"); FontSize = 13;
        UseLayoutRounding = true; SnapsToDevicePixels = true;
        LauncherStyles.Apply(this);

        var root = new Grid(); Content = root;
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var header = new StackPanel { Margin = new Thickness(24, 23, 24, 16) };
        var brandRow = new DockPanel();
        var badge = new Border { Background = Palette.Header, BorderBrush = Palette.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 5, 10, 5), VerticalAlignment = VerticalAlignment.Center, Child = _mode };
        _mode.FontSize = 11; _mode.Foreground = Palette.Foreground;
        DockPanel.SetDock(badge, Dock.Right); brandRow.Children.Add(badge);
        var logo = new Border { Background = Palette.Header, CornerRadius = new CornerRadius(12), Width = 46, Height = 46, Padding = new Thickness(7), Child = new Image { Source = brand } };
        RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
        DockPanel.SetDock(logo, Dock.Left); brandRow.Children.Add(logo);
        var name = new StackPanel { Margin = new Thickness(12, 0, 12, 0) };
        name.Children.Add(new TextBlock { Text = "径览", FontSize = 25, FontWeight = FontWeights.SemiBold });
        name.Children.Add(new TextBlock { Text = "FolderTrail · " + Program.Version + " 试用版", FontSize = 11, Foreground = Palette.Muted, Margin = new Thickness(0, 1, 0, 0) });
        brandRow.Children.Add(name); header.Children.Add(brandRow);
        header.Children.Add(Text("悬停展开，沿着目录继续浏览。", 13, true, new Thickness(0, 13, 0, 0)));
        root.Children.Add(header);

        var body = new StackPanel { Margin = new Thickness(24, 0, 20, 8) };
        _scroll = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Padding = new Thickness(0, 0, 4, 0) };
        Grid.SetRow(_scroll, 1); root.Children.Add(_scroll);

        var start = Card(body, "开始浏览", "先用独立测试资料确认手感，再接入日常桌面。");
        var startButtons = new Grid { Margin = new Thickness(0, 4, 0, 10) };
        startButtons.ColumnDefinitions.Add(new ColumnDefinition()); startButtons.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) }); startButtons.ColumnDefinitions.Add(new ColumnDefinition());
        var open = ActionButton("打开测试目录", controller.OpenFromLauncher, true);
        open.ToolTip = "首次打开第一层；暂时隐藏后，可恢复此前的层级和位置。";
        var demo = new Button { Content = "四层展开演示", ToolTip = "逐层展开示例目录，观察不同方向的级联。" };
        demo.Click += async (_, _) =>
        {
            if (controller.InteractionPaused) { SetStatus("请先完成当前操作，再预览层级。"); return; }
            demo.IsEnabled = false;
            try { await controller.DemonstrateAsync(); }
            catch (Exception error) { SetStatus("示例未能展开：" + error.Message, true); }
            finally { demo.IsEnabled = true; }
        };
        startButtons.Children.Add(open); Grid.SetColumn(demo, 2); startButtons.Children.Add(demo); start.Children.Add(startButtons);
        var secondary = new WrapPanel { Margin = new Thickness(-3, 0, -3, 0) };
        var shortcut = ActionButton("创建桌面测试入口", () => { string path = Demo.CreateShortcut(); SetStatus("已创建“" + Path.GetFileNameWithoutExtension(path) + "”，可在桌面悬停试用。"); });
        shortcut.ToolTip = "仅创建本软件的测试快捷方式；保留桌面上已有的其他入口。";
        var close = ActionButton("关闭整组", controller.Dismiss); close.ToolTip = "关闭当前目录链，清空本组撤销记录；下次从第一层开始。";
        foreach (var button in new[] { shortcut, close }) { button.Margin = new Thickness(3, 0, 3, 0); button.Padding = new Thickness(11, 6, 11, 6); button.MinHeight = 34; secondary.Children.Add(button); }
        start.Children.Add(secondary);

        var appearance = Card(body, "浏览偏好", "列表便于识别文件名，网格便于快速扫视图标。");
        _view.ItemsSource = new[] { "列表", "图标网格（4列）" };
        _theme.ItemsSource = new[] { "跟随系统", "浅色", "深色" };
        Row(appearance, "显示方式", "切换显示方式会收起当前目录面板。", _view, "显示方式");
        Row(appearance, "面板主题", "主题变化会保留当前目录位置。", _theme, "面板主题");
        Row(appearance, "逐层展开动画", "保留从来源条目展开的短暂过渡。", _animations, "逐层展开动画", true);

        var interaction = Card(body, "触发与方向", "悬停负责进入目录，长按负责指定展开方向。");
        Row(interaction, "悬停时间", "停留多久后展开，默认 500 毫秒。", Timing(_hover), "悬停时间（毫秒）");
        Row(interaction, "长按定向展开", "启用后，悬停功能仍然可用。", _gestures, "长按定向展开");
        Row(interaction, "长按时间", "默认 400 毫秒。出现箭头后拖动改向。", Timing(_hold), "长按时间（毫秒）", true);
        AutomationProperties.SetName(_hover, "悬停时间（毫秒）"); AutomationProperties.SetName(_hold, "长按时间（毫秒）");

        var desktop = Card(body, "桌面接入", "按需开启，随时可以关闭。");
        Row(desktop, "响应桌面文件夹", "关闭时仅访问专用测试资料；开启后支持普通本地文件夹及文件夹快捷方式。", _desktop, "桌面文件夹接入", true);
        desktop.Children.Add(Text("不会自动整理桌面，也不会开机自启。", 11, true, new Thickness(0, 10, 0, 0)));

        var tips = new StackPanel { Margin = new Thickness(5, 1, 5, 7) };
        tips.Children.Add(Text("双击打开文件 · Ctrl / Shift 多选 · F2 重命名 · Ctrl+Z 撤销", 11, true));
        tips.Children.Add(Text("打开文件后暂时隐藏可恢复原路径；Esc 或点击面板外关闭整组，会清空撤销记录。", 11, true, new Thickness(0, 5, 0, 0)));
        body.Children.Add(tips);

        var footer = new StackPanel { Margin = new Thickness(24, 12, 24, 12) };
        _validation.Foreground = Palette.Error; _validation.TextWrapping = TextWrapping.Wrap; _validation.Visibility = Visibility.Collapsed; _validation.Margin = new Thickness(0, 0, 0, 8);
        footer.Children.Add(_validation);
        var footerButtons = new DockPanel();
        var quit = _quit = ActionButton("退出径览", exit); quit.Padding = new Thickness(13, 7, 13, 7); quit.ToolTip = "退出后即可更新或删除整个独立程序文件夹。";
        DockPanel.SetDock(quit, Dock.Right); footerButtons.Children.Add(quit);
        _save.Style = (Style)Resources["FT.PrimaryButton"]; _save.Margin = new Thickness(0, 0, 8, 0); _save.Click += (_, _) => SaveDraft();
        DockPanel.SetDock(_save, Dock.Left); footerButtons.Children.Add(_save);
        var defaults = ActionButton("还原默认", () => { Fill(new Preferences()); MarkChanges(); SetStatus(_save.IsEnabled ? "默认值已填入，保存后生效。" : "当前已是默认设置。"); });
        defaults.Padding = new Thickness(11, 7, 11, 7); defaults.HorizontalAlignment = HorizontalAlignment.Left;
        footerButtons.Children.Add(defaults); footer.Children.Add(footerButtons);
        _dirtyHint.FontSize = 11; _dirtyHint.Foreground = Palette.Muted; _dirtyHint.Margin = new Thickness(0, 8, 0, 0); footer.Children.Add(_dirtyHint);
        Grid.SetRow(footer, 2); root.Children.Add(footer);

        _status.FontSize = 11.5; _status.TextWrapping = TextWrapping.Wrap; _status.Foreground = Palette.Muted; _status.MaxHeight = 40;
        var statusBar = new Border { Background = Palette.Header, BorderBrush = Palette.Border, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(24, 9, 24, 9), Child = _status };
        Grid.SetRow(statusBar, 3); root.Children.Add(statusBar);

        Fill(preferences); UpdateMode(); MarkChanges(); SetStatus("就绪。关闭本窗口后，可从托盘再次打开设置。");
        _hover.TextChanged += (_, _) => MarkChanges(); _hold.TextChanged += (_, _) => MarkChanges();
        _view.SelectionChanged += (_, _) => MarkChanges(); _theme.SelectionChanged += (_, _) => MarkChanges();
        foreach (var check in new[] { _gestures, _animations, _desktop }) { check.Checked += (_, _) => MarkChanges(); check.Unchecked += (_, _) => MarkChanges(); }
        PreviewKeyDown += (_, args) => { if (args.Key == Key.S && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { args.Handled = true; if (_save.IsEnabled) SaveDraft(); } };
        controller.StatusChanged += OnStatus;
        SourceInitialized += (_, _) => Native.DarkTitle(new WindowInteropHelper(this).Handle, Palette.Dark);
        Palette.Changed += ThemeChanged;
        Closed += (_, _) => { Palette.Changed -= ThemeChanged; controller.StatusChanged -= OnStatus; };
        Closing += (_, args) => { if (!Application.Current.Dispatcher.HasShutdownStarted) { args.Cancel = true; Hide(); } };
    }

    private static TextBlock Text(string value, double size, bool muted = false, Thickness margin = default) => new() { Text = value, FontSize = size, Foreground = muted ? Palette.Muted : Palette.Foreground, TextWrapping = TextWrapping.Wrap, LineHeight = size + 6, Margin = margin };
    private static StackPanel Card(Panel parent, string title, string description)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold });
        content.Children.Add(Text(description, 11.5, true, new Thickness(0, 5, 0, 15)));
        parent.Children.Add(new Border { Child = content, Background = Palette.Background, BorderBrush = Palette.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(19, 17, 19, 17), Margin = new Thickness(0, 0, 0, 12) });
        return content;
    }
    private static void Row(Panel parent, string title, string description, FrameworkElement control, string accessibleName, bool last = false)
    {
        var row = new Grid { Margin = new Thickness(0, 0, 0, last ? 0 : 16) };
        row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
        var label = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        label.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap });
        label.Children.Add(Text(description, 11, true, new Thickness(0, 4, 0, 0))); row.Children.Add(label);
        control.VerticalAlignment = VerticalAlignment.Center; control.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetName(control, accessibleName); Grid.SetColumn(control, 2); row.Children.Add(control); parent.Children.Add(row);
    }
    private static FrameworkElement Timing(TextBox input)
    {
        var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(input); var unit = Text("毫秒", 11.5, true, new Thickness(9, 0, 0, 0)); unit.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(unit, 1); row.Children.Add(unit); return row;
    }
    private Button ActionButton(string label, Action action, bool primary = false)
    {
        var button = new Button { Content = label };
        if (primary) button.Style = (Style)Resources["FT.PrimaryButton"];
        button.Click += (_, _) => { try { action(); } catch (Exception error) { SetStatus(error.Message, true); } };
        return button;
    }
    private void Fill(Preferences value)
    {
        _filling = true;
        _hover.Text = value.HoverMilliseconds.ToString(); _hold.Text = value.HoldMilliseconds.ToString();
        _view.SelectedIndex = value.Grid ? 1 : 0; _theme.SelectedIndex = value.Theme == "Light" ? 1 : value.Theme == "Dark" ? 2 : 0;
        _gestures.IsChecked = value.DirectionGestures; _animations.IsChecked = value.Animations; _desktop.IsChecked = !value.TestOnly;
        _hold.IsEnabled = value.DirectionGestures; _filling = false;
    }
    private void MarkChanges()
    {
        if (_filling) return;
        _hold.IsEnabled = _gestures.IsChecked == true;
        bool dirty = _hover.Text != _preferences.HoverMilliseconds.ToString() || (_gestures.IsChecked == true && _hold.Text != _preferences.HoldMilliseconds.ToString()) || _view.SelectedIndex != (_preferences.Grid ? 1 : 0) || _theme.SelectedIndex != (_preferences.Theme == "Light" ? 1 : _preferences.Theme == "Dark" ? 2 : 0) || _gestures.IsChecked != _preferences.DirectionGestures || _animations.IsChecked != _preferences.Animations || _desktop.IsChecked == _preferences.TestOnly;
        _save.IsEnabled = dirty;
        _dirtyHint.Text = dirty ? "有尚未保存的更改 · Ctrl+S 保存" : "设置已同步 · 关闭窗口后仍在托盘运行";
        _validation.Visibility = Visibility.Collapsed;
    }
    private void SaveDraft()
    {
        if (_controller.InteractionPaused) { SetStatus("请先完成当前文件操作、菜单或拖动，再保存设置。"); return; }
        if (!int.TryParse(_hover.Text, out int hover) || hover < 150 || hover > 2000) { Invalid(_hover, "悬停时间请填写 150—2000 之间的整数毫秒数。"); return; }
        int hold = _preferences.HoldMilliseconds;
        if (_gestures.IsChecked == true && (!int.TryParse(_hold.Text, out hold) || hold < 350 || hold > 2500)) { Invalid(_hold, "长按时间请填写 350—2500 之间的整数毫秒数。"); return; }
        var draft = _preferences.Copy(); draft.HoverMilliseconds = hover; draft.HoldMilliseconds = hold;
        draft.Grid = _view.SelectedIndex == 1; draft.Theme = _theme.SelectedIndex == 1 ? "Light" : _theme.SelectedIndex == 2 ? "Dark" : "System";
        draft.DirectionGestures = _gestures.IsChecked == true; draft.Animations = _animations.IsChecked == true; draft.TestOnly = _desktop.IsChecked != true;
        try
        {
            draft.Save();
            if (!_controller.Configure(draft)) { SetStatus("当前操作还未结束，设置会在下次启动时使用。", true); return; }
            _preferences = draft; Fill(draft); UpdateMode(); MarkChanges();
        }
        catch (Exception error) { SetStatus("设置未能保存：" + error.Message, true); }
    }
    private void Invalid(TextBox input, string message) { _validation.Text = message; _validation.Visibility = Visibility.Visible; input.Focus(); input.SelectAll(); }
    private void UpdateMode() => _mode.Text = _preferences.TestOnly ? "测试资料模式" : "桌面接入已开启";
    private void OnStatus(string message) => SetStatus(message);
    private void OnPreferencesChanged(Preferences preferences) { _preferences = preferences; MarkChanges(); }
    private void SetStatus(string message, bool error = false) { _status.Text = message; _status.ToolTip = message; _status.Foreground = error ? Palette.Error : Palette.Muted; }
    private void ThemeChanged() { if (IsLoaded) Native.DarkTitle(new WindowInteropHelper(this).Handle, Palette.Dark); }

    internal bool FooterFits => new[] { _save, _quit }.All(button =>
    {
        var bounds = button.TransformToAncestor(this).TransformBounds(new Rect(button.RenderSize));
        return button.ActualWidth >= 80 && button.ActualHeight >= 34 && bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= ActualWidth && bounds.Bottom <= ActualHeight;
    });
    internal bool SettingsScrolls => _scroll.ScrollableHeight > 0 && _scroll.ViewportHeight > 120;

    internal async Task ExportPreviewAsync(string name, double scroll = 0)
    {
        _scroll.ScrollToVerticalOffset(scroll); UpdateLayout();
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
        double scale = Native.Scale;
        var surface = (FrameworkElement)Content;
        var output = new RenderTargetBitmap((int)Math.Ceiling(surface.ActualWidth * scale), (int)Math.Ceiling(surface.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        output.Render(surface); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(output));
        string directory = Path.Combine(Paths.ProjectRoot, "artifacts"); Directory.CreateDirectory(directory);
        using var file = File.Create(Path.Combine(directory, name)); encoder.Save(file);
    }
}
