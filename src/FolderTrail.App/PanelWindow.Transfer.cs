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
using System.Windows.Documents;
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
    private Task NewFolderAsync()
    {
        string suggestion = I18n.T("panel.newFolderDefault");
        for (int index = 2; FileOperations.Exists(Path.Combine(State.Path, suggestion)); index++) suggestion = I18n.F("panel.newFolderIndexed", index);
        string? name = _controller.AskName(this, I18n.T("panel.menu.newFolder"), suggestion);
        return name == null || _closed ? Task.CompletedTask : _controller.OperateAsync([new(FileAction.NewFolder, State.Path, Name: name)], this);
    }

    private void OnDragOver(object sender, DragEventArgs args)
    {
        bool copy = args.KeyStates.HasFlag(DragDropKeyStates.ControlKey);
        var preferred = copy ? DragDropEffects.Copy : DragDropEffects.Move;
        _dropPaths ??= TransferFormats.DropPaths(args.Data);
        Point listPoint = args.GetPosition(_list);
        AutoScrollDuringDrag(listPoint);
        var position = ResolveDrop(listPoint, _dropPaths);
        string target = position.Target;
        _dropAllowed = TransferFormats.CanDrop(_dropPaths, target, copy, position.Placement != null) && AccessPolicy.Allows(target) && Directory.Exists(target) && (!_preferences.TestOnly || _dropPaths.All(path => FileOperations.IsInside(path, Paths.DemoRoot)));
        args.Effects = !_controller.Busy && _dropAllowed && args.AllowedEffects.HasFlag(preferred) ? preferred : DragDropEffects.None;
        bool valid = args.Effects != DragDropEffects.None;
        SetDropFeedback(valid ? position.Folder : null, valid && position.Placement == null);
        ShowInsertion(valid ? position.Start : null, position.End);
        UpdateSpringLoadedFolder(valid ? position.Folder : null);
        args.Handled = true;
    }

    private void AutoScrollDuringDrag(Point listPoint)
    {
        long now = Environment.TickCount64;
        if (now - _lastAutoScrollAt < 65) return;
        var scroll = FindScroll();
        if (scroll == null || scroll.ScrollableHeight <= 0) return;
        const double edge = 28;
        double step = _preferences.Grid ? 28 : 1;
        if (listPoint.Y >= 0 && listPoint.Y < edge && scroll.VerticalOffset > 0)
        {
            scroll.ScrollToVerticalOffset(Math.Max(0, scroll.VerticalOffset - step));
            _lastAutoScrollAt = now;
        }
        else if (listPoint.Y > _list.ActualHeight - edge && listPoint.Y <= _list.ActualHeight && scroll.VerticalOffset < scroll.ScrollableHeight)
        {
            scroll.ScrollToVerticalOffset(Math.Min(scroll.ScrollableHeight, scroll.VerticalOffset + step));
            _lastAutoScrollAt = now;
        }
    }

    private void UpdateSpringLoadedFolder(ListBoxItem? folderItem)
    {
        if (folderItem?.DataContext is not FileEntry entry || !entry.IsNavigableDirectory || !AccessPolicy.Allows(entry.NavigablePath))
        {
            _springFolderPath = null;
            return;
        }
        if (_dropPaths != null && _dropPaths.Any(path => FileOperations.IsInside(entry.NavigablePath, path)))
        {
            _springFolderPath = null;
            return;
        }
        long now = Environment.TickCount64;
        if (!FileOperations.Same(_springFolderPath, entry.NavigablePath))
        {
            _springFolderPath = entry.NavigablePath;
            _springSince = now;
            return;
        }
        if (now - _springSince >= 550)
        {
            _springSince = long.MaxValue;
            _controller.OpenChildForDrag(this, entry.NavigablePath, Bounds(folderItem), entry.FullPath);
        }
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
            if (entry.IsNavigableDirectory && center) return new(entry.NavigablePath, null, item, null, default);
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
        if (HasFilter)
            return new(State.Path, null, null, null, default);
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
        _card.BorderBrush = valid && target == null ? Palette.Accent : (_elevated ? Palette.ActiveBorder : Palette.Border);
    }
    private void ClearDropFeedback()
    {
        SetDropFeedback(null, false); ShowInsertion(null, default); _dropPaths = null; _springFolderPath = null;
    }
    private async void OnDragMove(object sender, MouseEventArgs args)
    {
        if (IsInlineRenaming) return;
        if (args.LeftButton != MouseButtonState.Pressed) { _dragStart = null; _dragPaths = null; RefreshHoverAtCursor(); return; }
        if (_controller.GestureArmed) { args.Handled = true; return; }
        if (_controller.Busy || _controller.Checking || _dragStart is not Point start) return;
        Point current = args.GetPosition(_list);
        if (Math.Abs(current.X - start.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(current.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStart = null; _pendingDeselect = null; _controller.CancelNormalHold();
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
        _desktopDrop = null; _inDragDrop = true; _controller.BeginDrag(); DragDropEffects result = DragDropEffects.None;
        try { result = DragDrop.DoDragDrop(_list, data, DragDropEffects.Copy | DragDropEffects.Move); }
        catch (Exception error) { Paths.Log("Drag out: " + error); }
        finally { _inDragDrop = false; _controller.EndDrag(); }
        if (_desktopDrop is { } drop) await _controller.OperateAsync(paths.Select(path => new ShellRequest(drop.Copy ? FileAction.Copy : FileAction.Move, path, drop.Target)).ToArray(), this);
        else if (!_controller.OwnDropReceived && TransferFormats.CompletedExternalDrop(data, result)) _controller.HideForExternalActivity();
    }
    private void RefreshHoverAtCursor()
    {
        if (_closed || _retiring || !IsVisible || IsInlineRenaming || Native.PrimaryButtonDown || Native.SecondaryButtonDown) return;
        if (_list.SelectedItems.Count >= 2 || Native.ControlDown || Native.ShiftDown) { _controller.CancelCandidate(this); return; }
        if (PresentationSource.FromVisual(_list) == null) return;
        var cursor = Native.Cursor();
        Point pos;
        try { pos = _list.PointFromScreen(new Point(cursor.X, cursor.Y)); }
        catch (InvalidOperationException) { return; }
        if (pos.X < 0 || pos.Y < 0 || pos.X > _list.ActualWidth || pos.Y > _list.ActualHeight) { _controller.CancelCandidate(this); return; }
        var hit = _list.InputHitTest(pos) as DependencyObject;
        if (hit != null && ItemsControl.ContainerFromElement(_list, hit) is ListBoxItem { DataContext: FileEntry entry } item && entry.IsNavigableDirectory && !IsFolderClickSuppressed(entry.FullPath) && AccessPolicy.Allows(entry.NavigablePath))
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
}
