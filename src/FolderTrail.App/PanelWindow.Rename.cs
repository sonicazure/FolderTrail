using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using FolderTrail.Core;
using ExpandDirection = FolderTrail.Core.ExpandDirection;

namespace FolderTrail;

internal sealed partial class PanelWindow
{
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
            boxRect = new Rect(x, Math.Clamp(y, HeaderHeight + 4, Math.Max(HeaderHeight + 4, _card.ActualHeight - FooterHeight - 30)), width, 26);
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
}
