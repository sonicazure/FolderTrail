using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

namespace FolderTrail;

internal sealed partial class BrowserController
{
    internal void ObserveRename(ShellChange change)
    {
        if (_busy || _disposed || _preferences.ManualOrders.Count == 0) return;
        var draft = _preferences.Copy(); ManualOrder.ApplyChanges(draft, [change]);
        if (ManualOrder.Same(_preferences.ManualOrders, draft.ManualOrders)) return;
        try { draft.Save(); ApplySavedPreferences(draft); }
        catch (Exception error) { Paths.Log("Rename order: " + error); Report(I18n.T("status.renameOrderSaveFailed")); }
    }
    private void ApplySavedPreferences(Preferences draft)
    {
        _preferences = draft; AccessPolicy.Current = draft;
        foreach (var window in _windows) window.UpdatePreferences(draft);
        PreferencesChanged?.Invoke(draft);
    }
    private async Task<bool> SaveOrderChangesAsync(IReadOnlyList<ShellChange> changes, ManualPlacement? placement, string[] names, bool attach)
    {
        var before = ManualOrder.Copy(_preferences.ManualOrders);
        var draft = _preferences.Copy();
        await Task.Run(() =>
        {
            ManualOrder.ApplyChanges(draft, changes);
            if (placement != null && names.Length > 0) ManualOrder.Place(draft, placement, names);
        });
        var touched = ManualOrder.ChangedKeys(before, draft.ManualOrders);
        if (touched.Count == 0) return false;
        draft.Save(); ApplySavedPreferences(draft);
        await _files.RecordOrderUndoAsync(placement?.Folder ?? changes.First().Original, () => Application.Current.Dispatcher.Invoke(() =>
        {
            var restored = _preferences.Copy();
            foreach (string key in touched)
            {
                if (before.TryGetValue(key, out var order)) restored.ManualOrders[key] = (string[])order.Clone();
                else restored.ManualOrders.Remove(key);
            }
            restored.Save(); ApplySavedPreferences(restored); return true;
        }), attach);
        return true;
    }
    internal void ChangeFolderSort(PanelWindow panel, string? sortBy = null, bool? descending = null)
    {
        if (_busy || GestureArmed) return;
        var draft = _preferences.Copy(); string key = ManualOrder.Key(panel.State.Path);
        if (sortBy == "Manual") draft.ManualOrders[key] = panel.EntryNames;
        else
        {
            draft.ManualOrders.Remove(key);
            if (sortBy != null) draft.SortBy = sortBy;
            if (descending != null) draft.SortDescending = descending.Value;
        }
        try { draft.Save(); ApplySavedPreferences(draft); RefreshViews(); }
        catch (Exception error) { Report(I18n.F("status.sortSaveFailed", error.Message)); }
    }
}
