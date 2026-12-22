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

    private string _appliedFilterQuery = "";

    private void ApplyCurrentFilter(bool selectFirst)
    {
        // Appending ASCII letters or digits narrows both name and initials matches.
        // Replacements, IME commits, mixed tokens and backspace need a full search.
        var source = _allEntries;
        if (_appliedFilterQuery.Length > 0 && _filterQuery.Length > _appliedFilterQuery.Length
            && _filterQuery.StartsWith(_appliedFilterQuery, StringComparison.Ordinal)
            && _filterQuery.All(char.IsAsciiLetterOrDigit) && _list.ItemsSource is List<FileEntry> previous)
            source = previous;
        var visible = FilterEntries(source);
        if (visible.Count == source.Count) visible = source;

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
            if (!ReferenceEquals(_list.ItemsSource, visible)) _list.ItemsSource = visible;
            _appliedFilterQuery = _filterQuery;
            if (selectFirst && visible.Count > 0)
            {
                _list.SelectedItems.Clear();
                _list.SelectedItem = visible[0];
            }
            else if (_filterQuery.Length == 0 && previousSelection.Length > 0)
            {
                _list.SelectedItems.Clear();
                RestoreSelection(visible, previousSelection);
            }
        }
        finally { _applyingEntries = false; }
        UpdateEmptyState(visible.Count);
        UpdateSelectionFeedback();
    }

    private List<FileEntry> FilterEntries(List<FileEntry> entries)
    {
        if (_filterQuery.Length == 0) return entries;
        var query = new EntryFilter.Query(_filterQuery);
        return entries.FindAll(entry => entry.Matches(query));
    }
}
