using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace FolderTrail;

internal sealed partial class BrowserController
{
    internal string? AskName(PanelWindow owner, string title, string current, bool fileName = false)
    {
        if (_busy || _editing || GestureArmed || !_windows.Contains(owner) || !owner.IsVisible) return null;
        owner.RememberKeyboardFocus();
        _hold?.Prefetch?.Cancel();
        _busy = true; _candidate = null; _hold = null; _headerDrag = null; CloseHint();
        try { return NameDialog.Ask(owner, title, current, fileName); }
        finally { _busy = false; CheckMissingDirectories(); Application.Current.Dispatcher.BeginInvoke(new Action(RefreshViews), DispatcherPriority.Background); }
    }
    internal void SystemMenu(PanelWindow owner, string[] paths, Func<string, bool> route)
    {
        if (_busy || _editing || GestureArmed || !_windows.Contains(owner) || !owner.IsVisible) return;
        _hold?.Prefetch?.Cancel();
        _busy = true; _candidate = null; _hold = null; _headerDrag = null; CloseHint();
        foreach (var window in _windows) window.SetTopmostMode(false);
        try { ShellContextMenu.Show(owner, paths, route); }
        catch (Exception error) { Paths.Log("System menu: " + error); MessageBox.Show(owner, I18n.F("status.systemMenuFailed", error.Message), I18n.T("app.name")); }
        finally { _busy = false; SyncTopmost(); CheckMissingDirectories(); Application.Current.Dispatcher.BeginInvoke(new Action(RefreshViews), DispatcherPriority.Background); }
    }
    internal async Task<bool> OperateAsync(IReadOnlyList<ShellRequest> requests, PanelWindow owner, ManualPlacement? placement = null)
    {
        if (_busy || GestureArmed || requests.Count == 0 || !_windows.Contains(owner) || !owner.IsVisible) return false;
        bool complete = false;
        owner.RememberKeyboardFocus();
        _hold?.Prefetch?.Cancel();
        _busy = true; _candidate = null; _hold = null; _headerDrag = null; CloseHint();
        foreach (var window in _windows) window.SetTopmostMode(false);
        try
        {
            Report(I18n.T("status.processingFiles"));
            int undoBefore = _files.UndoCount;
            var nativeRequests = requests.Where(request => placement == null || request.Action != FileAction.Move || !FileOperations.Same(Path.GetDirectoryName(request.Source), placement.Folder)).ToArray();
            var changes = nativeRequests.Length == 0 ? new List<ShellChange>() : await _files.ExecuteAsync(nativeRequests, new WindowInteropHelper(owner).Handle);
            complete = changes.Count == nativeRequests.Length;
            foreach (var window in _windows) window.ApplyChanges(changes);
            var names = changes.Where(change => change.Actual != null && FileOperations.Same(Path.GetDirectoryName(change.Actual), placement?.Folder)).Select(change => Path.GetFileName(change.Actual!))
                .Concat(placement == null ? [] : requests.Where(request => request.Action == FileAction.Move && FileOperations.Same(Path.GetDirectoryName(request.Source), placement.Folder)).Select(request => Path.GetFileName(request.Source))).ToArray();
            bool ordered = await SaveOrderChangesAsync(changes, placement, names, _files.UndoCount > undoBefore);
            Report(ordered ? I18n.T("status.orderSavedUndoable") : changes.Count == 0 ? I18n.T("status.noFileChanges") : I18n.F("status.opsCompletedUndoable", changes.Count));
        }
        catch (OperationCanceledException) { Report(I18n.T("status.opsCancelledPartial")); }
        catch (Exception error) { Paths.Log("File operation: " + error); MessageBox.Show(owner, error.Message, I18n.T("app.name"), MessageBoxButton.OK, MessageBoxImage.Information); }
        finally
        {
            _busy = false;
            SyncTopmost();
            CheckMissingDirectories();
            foreach (var window in _windows.ToArray()) await window.ReloadAsync();
            SaveDiagnostics();
        }
        return complete;
    }
    internal async Task UndoAsync(PanelWindow owner)
    {
        if (_busy || _editing || GestureArmed || !_windows.Contains(owner) || !owner.IsVisible) return;
        if (!CanUndo) { Report(I18n.T("status.nothingToUndo")); return; }
        owner.RememberKeyboardFocus();
        _hold?.Prefetch?.Cancel();
        _busy = true; _candidate = null; _hold = null; _headerDrag = null; CloseHint();
        foreach (var window in _windows) window.SetTopmostMode(false);
        try
        {
            bool undone = await _files.UndoAsync(new WindowInteropHelper(owner).Handle, message => Application.Current.Dispatcher.Invoke(() => MessageBox.Show(owner, message, I18n.T("status.undoConfirmTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes));
            foreach (var window in _windows) window.ApplyChanges(_files.LastUndone);
            Report(undone ? I18n.T("status.undone") : I18n.T("status.undoNoneOrCancelled"));
        }
        catch (OperationCanceledException) { Report(I18n.T("status.undoCancelled")); }
        catch (Exception error) { Paths.Log("Undo: " + error); MessageBox.Show(owner, error.Message, I18n.T("app.name"), MessageBoxButton.OK, MessageBoxImage.Information); }
        finally { _busy = false; SyncTopmost(); CheckMissingDirectories(); foreach (var window in _windows.ToArray()) await window.ReloadAsync(); SaveDiagnostics(); }
    }
    internal bool CanUndo => !_busy && _files.UndoCount > 0;
}
