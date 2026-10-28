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
    internal static string Version => typeof(Program).Assembly.GetName().Version?.ToString(3) ?? "试用版";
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
            Paths.Log("Started " + Version + "; testOnly=" + preferences.TestOnly + "; portable data=" + Paths.Data);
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
