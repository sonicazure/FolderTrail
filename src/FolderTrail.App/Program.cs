using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FolderTrail;

internal static class Program
{
    internal static string Version => typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "2.1.0";
    internal static bool UiCheck => Array.IndexOf(Environment.GetCommandLineArgs(), "--ui-check") >= 0 || File.Exists(Path.Combine(Paths.Data, "ui-check.marker"));

    [STAThread]
    private static int Main()
    {
        string[] cliArgs = Environment.GetCommandLineArgs();
        bool speedCheck = Array.IndexOf(cliArgs, "--speed-check") >= 0;
        bool browsingCheck = speedCheck || Array.IndexOf(cliArgs, "--browse-check") >= 0;
        bool interactionCheck = browsingCheck || Array.IndexOf(cliArgs, "--interaction-check") >= 0;
        string reportName = speedCheck ? "speed-checks.json" : browsingCheck ? "browse-checks.json" : "interaction-checks.json";
        bool silentLaunch = Array.IndexOf(cliArgs, "--silent") >= 0;
        if (Array.IndexOf(cliArgs, "--shell-check") >= 0) return ShellChecks.Run();
        if (Array.IndexOf(cliArgs, "--folder-check") >= 0) return FolderReaderChecks.Run();
        if (Array.IndexOf(cliArgs, "--conflict-check") >= 0) return ConflictChecks.Run();

        string instanceName = interactionCheck ? "Local\\FolderTrail.Prototype.Check" : "Local\\FolderTrail.Prototype";
        using var mutex = new Mutex(true, instanceName, out bool created);
        using var activate = new EventWaitHandle(false, EventResetMode.AutoReset, instanceName + ".Activate");
        if (!created)
        {
            if (interactionCheck) return 2;
            if (!silentLaunch) activate.Set();
            return 0;
        }

        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        // Unlock WPF Timeline frame rate from its 60fps default to match native high-refresh displays (120/144/165/240 Hz).
        try
        {
            int targetFps = Math.Clamp(Native.DisplayRefreshRate, 60, 240);
            System.Windows.Media.Animation.Timeline.DesiredFrameRateProperty.OverrideMetadata(
                typeof(System.Windows.Media.Animation.Timeline),
                new FrameworkPropertyMetadata(targetFps));
        }
        catch { }
        BrowserController? controller = null;
        NativeTrayIcon? tray = null;
        TrayMenuWindow? activeTrayMenu = null;
        RegisteredWaitHandle? wait = null;
        UserPreferenceChangedEventHandler? themeChanged = null;
        Action? languageChanged = null;
        string? checkDirectory = null;
        bool checkPassed = false;
        try
        {
            if (interactionCheck)
            {
                do { checkDirectory = Path.Combine(Paths.ProjectRoot, "artifacts", "qa-" + Guid.NewGuid().ToString("N")[..8]); } while (Directory.Exists(checkDirectory));
                Directory.CreateDirectory(checkDirectory);
                Paths.CheckBase = checkDirectory;
            }
            Directory.CreateDirectory(Paths.Data);
            string probe = Path.Combine(Paths.Data, ".write-check-" + Guid.NewGuid().ToString("N"));
            try { File.WriteAllText(probe, ""); }
            finally { if (File.Exists(probe)) File.Delete(probe); }

            if (interactionCheck || UiCheck) Demo.Ensure();
            var preferences = Preferences.Load();
            if (interactionCheck)
            {
                // Always isolate automated checks strictly inside the temporary qa directory.
                preferences.TestOnly = true;
            }
            Palette.Theme = preferences.Theme;
            Palette.Tone = preferences.GestureTone;
            I18n.SetLanguage(preferences.Language);
            AccessPolicy.Current = preferences;
            themeChanged = (_, _) => { if (!application.Dispatcher.HasShutdownStarted) application.Dispatcher.BeginInvoke(Palette.Refresh); };
            SystemEvents.UserPreferenceChanged += themeChanged;

            controller = new BrowserController(preferences);
            var window = new LauncherWindow(controller, preferences, () => { if (!controller.Busy) application.Shutdown(interactionCheck ? 3 : 0); }, checkMode: interactionCheck);
            if (interactionCheck) { window.ShowActivated = false; window.ShowInTaskbar = false; }
            application.MainWindow = window;

            void ShowWindow()
            {
                window.Show();
                if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
                window.Activate();
                window.UpdateStatusBadge();
            }

            void RefreshTrayText()
            {
                if (tray != null)
                    tray.Text = controller.DesktopHoverPaused ? I18n.T("app.trayTooltipPaused") : I18n.F("app.trayTooltip", Version);
            }

            void TogglePause()
            {
                bool paused = !controller.DesktopHoverPaused;
                controller.SetDesktopHoverPaused(paused);
                window.UpdateStatusBadge();
                RefreshTrayText();
            }

            void ShowTrayMenu()
            {
                activeTrayMenu?.Close();
                var cursor = Native.Cursor();
                var menu = new TrayMenuWindow(
                    controller.DesktopHoverPaused,
                    cursor,
                    onOpenSettings: ShowWindow,
                    onToggleRecall: () => controller.ToggleGlobalRecall(),
                    onTogglePause: TogglePause,
                    onExit: () => { if (!controller.Busy) application.Shutdown(interactionCheck ? 3 : 0); });
                activeTrayMenu = menu;
                Action dismissMenu = menu.DismissQuietly;
                controller.RegisterTrayMenu(menu.ContainsScreenPoint, dismissMenu);
                menu.Closed += (_, _) =>
                {
                    controller.UnregisterTrayMenu(dismissMenu);
                    if (ReferenceEquals(activeTrayMenu, menu)) activeTrayMenu = null;
                };
                // Never Activate() the tray menu: keeping ShowActivated=false + WS_EX_NOACTIVATE prevents Windows 11's overflow tray flyout from auto-closing.
                menu.Show();
            }

            tray = new NativeTrayIcon(I18n.F("app.trayTooltip", Version), visible: !interactionCheck);
            tray.LeftClick += () => application.Dispatcher.BeginInvoke(ShowWindow);
            tray.RightClick += () => application.Dispatcher.BeginInvoke(ShowTrayMenu);
            languageChanged = () => { if (!application.Dispatcher.HasShutdownStarted) application.Dispatcher.BeginInvoke(RefreshTrayText); };
            I18n.Changed += languageChanged;

            wait = ThreadPool.RegisterWaitForSingleObject(activate, (_, _) => application.Dispatcher.BeginInvoke(ShowWindow), null, Timeout.Infinite, false);
            application.DispatcherUnhandledException += (_, args) =>
            {
                Paths.Log("Unhandled UI: " + args.Exception);
                args.Handled = true;
                if (interactionCheck) { application.Shutdown(1); return; }
                MessageBox.Show(I18n.T("app.unhandledError"), I18n.T("app.fullName"), MessageBoxButton.OK, MessageBoxImage.Information);
            };

            Paths.Log("Started " + Version + "; testOnly=" + preferences.TestOnly + "; silent=" + silentLaunch + "; firstRunCompleted=" + preferences.FirstRunCompleted + "; portable data=" + Paths.Data);

            if (interactionCheck)
            {
                Paths.WriteAtomic(Path.Combine(Paths.ProjectRoot, "artifacts", reportName), "{\"status\":\"running\",\"checks\":[],\"error\":\"Check has not completed.\"}");
                window.Loaded += async (_, _) =>
                {
                    checkPassed = await controller.RunInteractionChecksAsync(browsingCheck, reportName);
                    application.Shutdown(checkPassed ? 0 : 1);
                };
                window.Show();
                Native.SendToBack(new WindowInteropHelper(window).Handle);
            }
            else if (!(silentLaunch || (preferences.StartMinimized && preferences.FirstRunCompleted)))
            {
                window.Show();
            }

            return application.Run();
        }
        catch (Exception error)
        {
            Paths.Log("Startup: " + error);
            if (interactionCheck) return 1;
            MessageBox.Show(I18n.F("app.startupError", error.Message), I18n.T("app.fullName"), MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
        finally
        {
            activeTrayMenu?.Close();
            wait?.Unregister(null);
            controller?.Dispose();
            if (themeChanged != null) SystemEvents.UserPreferenceChanged -= themeChanged;
            if (languageChanged != null) I18n.Changed -= languageChanged;
            if (tray != null) { tray.Visible = false; tray.Dispose(); }
            if (checkDirectory != null && checkPassed)
            {
                try { FileOperations.DeleteJournalDirectory(checkDirectory, Path.Combine(Paths.ProjectRoot, "artifacts")); }
                catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException) { Paths.Log("Check cleanup: " + cleanupError.Message); }
            }
            Paths.CheckBase = null;
            if (created) mutex.ReleaseMutex();
        }
    }
}

internal sealed class TrayMenuWindow : Window
{
    private const double MenuWidth = 164;
    private const double ShadowMargin = 6;
    private const int WmMouseActivate = 0x0021;
    private const int MaNoActivate = 3;
    private readonly FolderTrail.Core.ScreenPoint _anchor;
    private readonly SolidColorBrush _bgBrush;
    private readonly SolidColorBrush _borderBrush;
    private readonly SolidColorBrush _fgBrush;
    private readonly SolidColorBrush _hoverBrush;
    private readonly SolidColorBrush _dividerBrush;
    private readonly SolidColorBrush _accentBrush;
    private readonly SolidColorBrush _mutedBrush;
    private HwndSource? _hwndSource;
    private bool _closing;

    internal TrayMenuWindow(bool hoverPaused, FolderTrail.Core.ScreenPoint anchor,
        Action onOpenSettings, Action onToggleRecall, Action onTogglePause, Action onExit,
        bool backgroundCheck = false, bool? forceDark = null)
    {
        _anchor = anchor;
        bool dark = forceDark ?? Palette.SystemTrayDark;
        var tone = Palette.Resolve(Palette.Tone, dark);

        // Compact non-activating tray menu harmonized with the active global color tone (Aqua / Amber / Mist).
        _bgBrush = FreezeBrush(tone.Background);
        _borderBrush = FreezeBrush(tone.Border);
        _fgBrush = FreezeBrush(tone.Foreground);
        _hoverBrush = FreezeBrush(tone.HoverFill);
        _dividerBrush = FreezeBrush(tone.Border);
        _accentBrush = FreezeBrush(tone.Accent);
        _mutedBrush = FreezeBrush(tone.Muted);

        Title = I18n.T("app.trayMenuTitle");
        MinWidth = MenuWidth + 2 * ShadowMargin;
        MaxWidth = 280 + 2 * ShadowMargin;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = !backgroundCheck;
        Background = System.Windows.Media.Brushes.Transparent;
        Foreground = _fgBrush;
        FontFamily = Typography.Ui;
        FontSize = 12;
        Typography.Apply(this);
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;

        // Compact functional list only (no software title banner).
        var items = new StackPanel { Margin = new Thickness(4) };
        items.Children.Add(MenuRow(I18n.T("tray.openSettings"), bold: true, checkState: null, action: onOpenSettings));
        items.Children.Add(MenuRow(I18n.T("tray.toggleRecall"), bold: false, checkState: null, action: onToggleRecall));
        items.Children.Add(MenuRow(hoverPaused ? I18n.T("tray.resume") : I18n.T("tray.pause"), bold: false, checkState: hoverPaused, action: onTogglePause));
        items.Children.Add(Divider());
        items.Children.Add(MenuRow(I18n.T("tray.exit"), bold: false, checkState: null, action: onExit));

        var card = new Border
        {
            Margin = new Thickness(ShadowMargin),
            CornerRadius = new CornerRadius(8),
            Background = _bgBrush,
            BorderBrush = _borderBrush,
            BorderThickness = new Thickness(1),
            Effect = new DropShadowEffect { BlurRadius = 11, ShadowDepth = 2, Opacity = dark ? 0.44 : 0.16, Color = Colors.Black },
            Child = items
        };
        var outer = new Grid { Background = System.Windows.Media.Brushes.Transparent };
        outer.Children.Add(card);
        Content = outer;

        SourceInitialized += (_, _) =>
        {
            nint hwnd = new WindowInteropHelper(this).Handle;
            Native.MakeNoActivate(hwnd);
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProc);
        };
        Loaded += (_, _) => PlaceNearAnchor();
        Closed += (_, _) =>
        {
            _closing = true;
            _hwndSource?.RemoveHook(WndProc);
            _hwndSource = null;
        };
        PreviewKeyDown += (_, args) => { if (args.Key == Key.Escape) { args.Handled = true; DismissQuietly(); } };
    }

    private static SolidColorBrush FreezeBrush(System.Windows.Media.Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WmMouseActivate)
        {
            handled = true;
            return new nint(MaNoActivate);
        }
        return 0;
    }

    internal bool ContainsScreenPoint(FolderTrail.Core.ScreenPoint point)
    {
        if (_closing || !IsVisible) return false;
        nint hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != 0 && Native.TryGetWindowBoundsPhysical(hwnd, out var bounds))
            return bounds.Contains(point);
        return false;
    }

    internal async System.Threading.Tasks.Task ExportPreviewAsync(string name)
    {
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

    private Border Divider() => new()
    {
        Height = 1,
        Background = _dividerBrush,
        Margin = new Thickness(6, 3, 6, 3)
    };

    private Button MenuRow(string label, bool bold, bool? checkState, Action action)
    {
        var dock = new DockPanel { LastChildFill = true };
        if (checkState == true)
        {
            var badge = new Border
            {
                Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                Background = _accentBrush,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 1, 0)
            };
            DockPanel.SetDock(badge, Dock.Right);
            dock.Children.Add(badge);
        }
        dock.Children.Add(new TextBlock
        {
            Text = label,
            FontWeight = bold ? Typography.HeadingWeight : FontWeights.Normal,
            Foreground = _fgBrush,
            VerticalAlignment = VerticalAlignment.Center
        });

        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter(Control.BackgroundProperty, System.Windows.Media.Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        var template = new ControlTemplate(typeof(Button));
        var chrome = new FrameworkElementFactory(typeof(Border));
        chrome.Name = "Chrome";
        chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        chrome.SetValue(Border.PaddingProperty, new Thickness(9, 5, 9, 5));
        chrome.SetValue(Border.BackgroundProperty, System.Windows.Media.Brushes.Transparent);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        chrome.AppendChild(presenter);
        template.VisualTree = chrome;
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, _hoverBrush, "Chrome"));
        template.Triggers.Add(hover);
        style.Setters.Add(new Setter(Control.TemplateProperty, template));

        var button = new Button { Content = dock, Style = style };
        button.Click += (_, _) =>
        {
            DismissQuietly();
            action();
        };
        return button;
    }

    private void PlaceNearAnchor()
    {
        UpdateLayout();
        double scale = Native.ScaleForPoint(_anchor);
        var work = Native.WorkArea(_anchor);
        double physicalW = ActualWidth * scale;
        double physicalH = ActualHeight * scale;
        double x = Math.Clamp(_anchor.X - physicalW + 20 * scale, work.X + 4 * scale, Math.Max(work.X, work.Right - physicalW - 4 * scale));
        double y = _anchor.Y - physicalH - 6 * scale;
        if (y < work.Y) y = Math.Min(work.Bottom - physicalH - 4 * scale, _anchor.Y + 6 * scale);
        y = Math.Clamp(y, work.Y + 4 * scale, Math.Max(work.Y, work.Bottom - physicalH - 4 * scale));
        nint hwnd = new WindowInteropHelper(this).Handle;
        Native.SetWindowBoundsPhysical(hwnd, new FolderTrail.Core.ScreenRect(x, y, physicalW, physicalH));
    }

    internal void DismissQuietly()
    {
        if (_closing) return;
        _closing = true;
        try { Close(); } catch { }
    }
}
