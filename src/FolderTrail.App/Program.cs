using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace FolderTrail;

internal static class Program
{
    internal static bool UiCheck => Array.IndexOf(Environment.GetCommandLineArgs(), "--ui-check") >= 0 || File.Exists(Path.Combine(Paths.Data, "ui-check.marker"));
    [STAThread]
    private static int Main()
    {
        bool interactionCheck = Array.IndexOf(Environment.GetCommandLineArgs(), "--interaction-check") >= 0;
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--shell-check") >= 0) return ShellChecks.Run();
        if (Array.IndexOf(Environment.GetCommandLineArgs(), "--conflict-check") >= 0) return ConflictChecks.Run();
        string instanceName = interactionCheck ? "Local\\FolderTrail.Prototype.Check" : "Local\\FolderTrail.Prototype";
        using var mutex = new Mutex(true, instanceName, out bool created);
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + ".Activate");
        if (!created)
        {
            if (interactionCheck) return 2;
            activate.Set(); return 0;
        }
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        BrowserController? controller = null;
        Forms.NotifyIcon? tray = null;
        System.Drawing.Icon? trayIcon = null;
        RegisteredWaitHandle? wait = null;
        UserPreferenceChangedEventHandler? themeChanged = null;
        string? checkDirectory = null;
        bool checkPassed = false;
        try
        {
            if (interactionCheck)
            {
                do { checkDirectory = Path.Combine(Paths.ProjectRoot, "artifacts", "qa-" + Guid.NewGuid().ToString("N")[..8]); } while (Directory.Exists(checkDirectory));
                Directory.CreateDirectory(checkDirectory); Paths.CheckBase = checkDirectory;
            }
            Directory.CreateDirectory(Paths.Data);
            string probe = Path.Combine(Paths.Data, ".write-check-" + Guid.NewGuid().ToString("N"));
            try { File.WriteAllText(probe, ""); }
            finally { if (File.Exists(probe)) File.Delete(probe); }
            Demo.Ensure();
            var preferences = Preferences.Load();
            Palette.Theme = preferences.Theme;
            AccessPolicy.Current = preferences;
            themeChanged = (_, _) => { if (!application.Dispatcher.HasShutdownStarted) application.Dispatcher.BeginInvoke(Palette.Refresh); };
            SystemEvents.UserPreferenceChanged += themeChanged;
            controller = new BrowserController(preferences);
            var window = new LauncherWindow(controller, preferences, () => { if (!controller.Busy) application.Shutdown(interactionCheck ? 3 : 0); });
            if (interactionCheck) { window.ShowActivated = false; window.ShowInTaskbar = false; }
            application.MainWindow = window;
            void ShowWindow() { window.Show(); if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal; window.Activate(); }
            trayIcon = Environment.ProcessPath is { } executable ? System.Drawing.Icon.ExtractAssociatedIcon(executable) : null;
            tray = new Forms.NotifyIcon { Text = "FolderTrail 径览 · 试用版", Icon = trayIcon ?? System.Drawing.SystemIcons.Application, Visible = !interactionCheck };
            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("设置与测试", null, (_, _) => application.Dispatcher.Invoke(ShowWindow));
            menu.Items.Add("退出", null, (_, _) => application.Dispatcher.Invoke(() => { if (!controller.Busy) application.Shutdown(interactionCheck ? 3 : 0); }));
            tray.ContextMenuStrip = menu;
            tray.MouseClick += (_, args) => { if (args.Button == Forms.MouseButtons.Left) application.Dispatcher.Invoke(ShowWindow); };
            wait = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => application.Dispatcher.BeginInvoke(ShowWindow), null, Timeout.Infinite, false);
            application.DispatcherUnhandledException += (_, args) =>
            {
                Paths.Log("Unhandled UI: " + args.Exception);
                args.Handled = true;
                if (interactionCheck) { application.Shutdown(1); return; }
                MessageBox.Show("刚才的操作未能完成。请关闭面板后重试；问题已记录在软件自己的 data 文件夹内。", "FolderTrail 径览", MessageBoxButton.OK, MessageBoxImage.Information);
            };
            Paths.Log("Started 0.2.1; testOnly=" + preferences.TestOnly + "; portable data=" + Paths.Data);
            if (interactionCheck)
            {
                Paths.WriteAtomic(Path.Combine(Paths.ProjectRoot, "artifacts", "interaction-checks.json"), "{\"status\":\"running\",\"checks\":[],\"error\":\"Check has not completed.\"}");
                window.Loaded += async (_, _) => { checkPassed = await controller.RunInteractionChecksAsync(); application.Shutdown(checkPassed ? 0 : 1); };
            }
            window.Show(); if (interactionCheck) Native.SendToBack(new WindowInteropHelper(window).Handle);
            return application.Run();
        }
        catch (Exception error)
        {
            Paths.Log("Startup: " + error);
            if (interactionCheck) return 1;
            MessageBox.Show("径览暂时无法启动：" + error.Message, "FolderTrail 径览", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
        finally
        {
            wait?.Unregister(null); controller?.Dispose();
            if (themeChanged != null) SystemEvents.UserPreferenceChanged -= themeChanged;
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            trayIcon?.Dispose();
            if (checkDirectory != null && checkPassed)
            {
                try { FileOperations.DeleteJournalDirectory(checkDirectory, Path.Combine(Paths.ProjectRoot, "artifacts")); }
                catch (Exception cleanupError) when (cleanupError is System.IO.IOException or UnauthorizedAccessException) { Paths.Log("Check cleanup: " + cleanupError.Message); }
            }
            Paths.CheckBase = null;
            if (created) mutex.ReleaseMutex();
        }
    }
}

internal sealed class LauncherWindow : Window
{
    internal LauncherWindow(BrowserController controller, Preferences preferences, Action exit)
    {
        Title = "FolderTrail 径览 — 交互原型";
        Icon = BitmapFrame.Create(new Uri("pack://application:,,,/Assets/FolderTrail.ico"));
        Width = 560; Height = 730; MinWidth = 520; MinHeight = 540;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Palette.Background; Foreground = Palette.Foreground;
        FontFamily = new FontFamily("Segoe UI, Microsoft YaHei UI"); FontSize = 13;
        var root = new StackPanel { Margin = new Thickness(28, 22, 28, 20) };
        Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        root.Children.Add(new TextBlock { Text = "径览", FontSize = 28, FontWeight = FontWeights.SemiBold });
        root.Children.Add(new TextBlock { Text = "FolderTrail · 0.2.1 试用原型", Foreground = Palette.Muted, Margin = new Thickness(0, 3, 0, 16) });
        root.Children.Add(new TextBlock { Text = "先把四层目录用顺手", FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) });
        var introduction = new TextBlock { Text = "悬停展开子目录，长按后拖动可指定方向；打开文件后再次悬停入口，可恢复此前的层级。默认先用专用测试资料体验，可在下方启用桌面接入。", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 16), LineHeight = 22 }; root.Children.Add(introduction);
        var actions = new WrapPanel { Margin = new Thickness(-4, 0, -4, 10) };
        Button ActionButton(string label, Action action)
        {
            var button = new Button { Content = label, Padding = new Thickness(13, 8, 13, 8), Margin = new Thickness(4) };
            button.Click += (_, _) => { try { action(); } catch (Exception error) { MessageBox.Show(error.Message, "径览"); } };
            actions.Children.Add(button); return button;
        }
        ActionButton("打开 / 恢复测试目录", controller.OpenFromLauncher);
        var demo = ActionButton("四层示例", () => { });
        demo.Click += async (_, _) => { demo.IsEnabled = false; try { await controller.DemonstrateAsync(); } finally { demo.IsEnabled = true; } };
        ActionButton("创建桌面测试入口", () => { string path = Demo.CreateShortcut(); MessageBox.Show("桌面入口“" + Path.GetFileNameWithoutExtension(path) + "”已准备好。可把鼠标移到它上面停留片刻。", "径览"); });
        ActionButton("关闭整组", controller.Dismiss);
        root.Children.Add(actions);
        var settings = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        settings.ColumnDefinitions.Add(new ColumnDefinition()); settings.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        for (int index = 0; index < 7; index++) settings.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
        void Row(int index, string label, FrameworkElement control)
        {
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(text, index); settings.Children.Add(text);
            Grid.SetRow(control, index); Grid.SetColumn(control, 1); settings.Children.Add(control);
        }
        var hover = new TextBox { Text = preferences.HoverMilliseconds.ToString(), VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 0, 3) };
        var hold = new TextBox { Text = preferences.HoldMilliseconds.ToString(), VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 3, 0, 3) };
        System.Windows.Automation.AutomationProperties.SetName(hover, "悬停时间（毫秒）");
        System.Windows.Automation.AutomationProperties.SetName(hold, "长按时间（毫秒）");
        var view = new ComboBox { ItemsSource = new[] { "列表", "图标网格（4列）" }, SelectedIndex = preferences.Grid ? 1 : 0, Margin = new Thickness(0, 3, 0, 3) };
        var gestures = new CheckBox { Content = "启用", IsChecked = preferences.DirectionGestures, VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Foreground };
        Row(0, "悬停时间（毫秒）", hover); Row(1, "长按时间（毫秒）", hold); Row(2, "显示方式", view); Row(3, "长按定向展开", gestures);
        var theme = new ComboBox { ItemsSource = new[] { "跟随系统", "浅色", "深色" }, SelectedIndex = preferences.Theme == "Light" ? 1 : preferences.Theme == "Dark" ? 2 : 0, Margin = new Thickness(0, 3, 0, 3) };
        var animations = new CheckBox { Content = "启用", IsChecked = preferences.Animations, VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Foreground };
        Row(4, "面板主题", theme); Row(5, "逐层展开动画", animations);
        var desktop = new CheckBox { Content = "启用", IsChecked = !preferences.TestOnly, VerticalAlignment = VerticalAlignment.Center, Foreground = Palette.Foreground };
        System.Windows.Automation.AutomationProperties.SetName(view, "显示方式");
        System.Windows.Automation.AutomationProperties.SetName(gestures, "长按定向展开");
        System.Windows.Automation.AutomationProperties.SetName(theme, "面板主题");
        System.Windows.Automation.AutomationProperties.SetName(animations, "逐层展开动画");
        System.Windows.Automation.AutomationProperties.SetName(desktop, "桌面文件夹接入");
        Row(6, "桌面文件夹接入（试用）", desktop);
        root.Children.Add(settings);
        var save = new Button { Content = "保存设置", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(0, 4, 0, 14) };
        save.Click += (_, _) =>
        {
            if (controller.InteractionPaused) { MessageBox.Show("请先完成当前文件操作或拖动，再保存设置。", "径览"); return; }
            if (!int.TryParse(hover.Text, out int hoverMs) || !int.TryParse(hold.Text, out int holdMs)) { MessageBox.Show("请填写整数毫秒数。", "径览"); return; }
            var draft = preferences.Copy();
            draft.HoverMilliseconds = Math.Clamp(hoverMs, 150, 2000); draft.HoldMilliseconds = Math.Clamp(holdMs, 350, 2500);
            draft.Grid = view.SelectedIndex == 1; draft.DirectionGestures = gestures.IsChecked == true;
            draft.Theme = theme.SelectedIndex == 1 ? "Light" : theme.SelectedIndex == 2 ? "Dark" : "System";
            draft.Animations = animations.IsChecked == true;
            draft.TestOnly = desktop.IsChecked != true;
            try
            {
                draft.Save();
                if (controller.Configure(draft)) preferences = draft;
                hover.Text = preferences.HoverMilliseconds.ToString(); hold.Text = preferences.HoldMilliseconds.ToString();
            }
            catch (Exception error) { MessageBox.Show("设置未能保存：" + error.Message, "径览"); }
        };
        root.Children.Add(save);
        var status = new TextBlock { Text = "可以先点“四层示例”，观察各层如何展开。", TextWrapping = TextWrapping.Wrap, Foreground = Palette.Muted, Margin = new Thickness(0, 0, 0, 8) };
        controller.StatusChanged += message => status.Text = message;
        root.Children.Add(status);
        root.Children.Add(new TextBlock { Text = "支持复制、剪切、粘贴、回收站、重命名、新建和 Ctrl+Z。打开文件后暂时隐藏可恢复原路径；Esc 或点击面板外关闭整组，会清空撤销记录。桌面接入关闭时仅操作测试资料。", FontSize = 11, TextWrapping = TextWrapping.Wrap, Foreground = Palette.Muted, Margin = new Thickness(0, 0, 0, 10) });
        var quit = new Button { Content = "退出径览", HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(12, 5, 12, 5) };
        quit.Click += (_, _) => exit(); root.Children.Add(quit);
        SourceInitialized += (_, _) => Native.DarkTitle(new WindowInteropHelper(this).Handle, Palette.Dark);
        void UpdateTitleTheme() { if (IsLoaded) Native.DarkTitle(new WindowInteropHelper(this).Handle, Palette.Dark); }
        Palette.Changed += UpdateTitleTheme;
        Closed += (_, _) => Palette.Changed -= UpdateTitleTheme;
        Closing += (_, args) => { if (!Application.Current.Dispatcher.HasShutdownStarted) { args.Cancel = true; Hide(); } };
    }
}
