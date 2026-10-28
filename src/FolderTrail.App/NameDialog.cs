using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

namespace FolderTrail;

internal static class NameDialog
{
    internal static string? Ask(Window owner, string title, string current, bool fileName = false)
    {
        var dialog = new Window { Owner = owner, Icon = owner.Icon, Title = title, Width = 420, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, Background = Palette.Background, Foreground = Palette.Foreground, ShowInTaskbar = Program.UiCheck };
        LauncherStyles.Apply(dialog);
        dialog.SourceInitialized += (_, _) => Native.DarkTitle(new WindowInteropHelper(dialog).Handle, Palette.Dark);
        var content = new StackPanel { Margin = new Thickness(20) }; dialog.Content = content;
        content.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0, 0, 0, 12) });
        var text = new TextBox { Text = current, Padding = new Thickness(6), MinWidth = 300 };
        System.Windows.Automation.AutomationProperties.SetName(text, "名称"); content.Children.Add(text);
        var error = new TextBlock { Foreground = Palette.Error, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) }; content.Children.Add(error);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; content.Children.Add(actions);
        var save = new Button { Content = "确定", IsDefault = true, Padding = new Thickness(18, 6, 18, 6) }; actions.Children.Add(save);
        var cancel = new Button { Content = "取消", IsCancel = true, Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(8, 0, 0, 0) }; actions.Children.Add(cancel);
        string? result = null;
        save.Click += (_, _) =>
        {
            string value = text.Text;
            if (value.Length > 255) { error.Text = "名称不能超过 255 个字符，请缩短后重试。"; return; }
            string stem = value.Split('.')[0].ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(value) || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || value.EndsWith(' ') || value.EndsWith('.') || value == "." || value == ".." || stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && stem[3] >= '1' && stem[3] <= '9'))
            { error.Text = "请输入有效的 Windows 文件名，不要包含路径或末尾空格。"; return; }
            result = value; dialog.DialogResult = true;
        };
        dialog.Loaded += (_, _) => { text.Focus(); int dot = current.LastIndexOf('.'); text.Select(0, fileName && dot > 0 ? dot : current.Length); Keyboard.Focus(text); };
        return dialog.ShowDialog() == true ? result : null;
    }
}
