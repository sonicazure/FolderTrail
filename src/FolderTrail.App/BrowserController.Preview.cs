using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using FolderTrail.Core;

namespace FolderTrail;

internal sealed partial class BrowserController
{
    internal bool TogglePreviewFor(PanelWindow panel, FileEntry? explicitEntry = null, ScreenPoint? screenPoint = null)
    {
        if (_busy || _editing || _dragging || GestureArmed) return false;
        var cursor = screenPoint ?? Native.Cursor();
        var entry = explicitEntry ?? panel.EntryAtCursor(cursor) ?? panel.SelectedEntry;
        ScreenRect? customAnchor = null;
        if (entry == null && _windows.Count > 0 && ReferenceEquals(panel, _windows[0])
            && (_rootAnchor.Contains(cursor) || (_rootHitBounds.Width > 0 && _rootHitBounds.Contains(cursor)))
            && Directory.Exists(panel.State.Path))
        {
            // Pointer is still resting on the desktop root folder icon right after hover-open.
            var info = new DirectoryInfo(panel.State.Path);
            entry = new FileEntry(panel.State.Path, Paths.DisplayName(panel.State.Path), true, ShellIcons.For(panel.State.Path, true, false), info.LastWriteTimeUtc, 0);
            customAnchor = _rootAnchor;
        }
        if (entry == null)
        {
            if (IsPreviewOpen) { ClosePreview(); return true; }
            return false;
        }
        if (IsPreviewOpen && _preview != null && FileOperations.Same(_preview.CurrentPath, entry.FullPath))
        {
            ClosePreview();
            return true;
        }
        ShowPreview(panel, entry, customAnchor);
        return true;
    }

    internal void SyncPreviewSelection(PanelWindow panel, FileEntry? entry)
    {
        if (!IsPreviewOpen || !ReferenceEquals(_previewOwner, panel) || entry == null) return;
        ShowPreview(panel, entry);
    }

    private void ShowPreview(PanelWindow panel, FileEntry entry, ScreenRect? explicitAnchor = null)
    {
        // If this file is already open in a pinned independent preview window, bring it forward instead of duplicating.
        var existingPinned = _pinnedPreviews.FirstOrDefault(window => window.IsVisible && FileOperations.Same(window.CurrentPath, entry.FullPath));
        if (existingPinned != null)
        {
            if (!_checking) existingPinned.Activate();
            Report(I18n.F("status.previewAlreadyPinned", entry.Name));
            return;
        }

        _leaveSince = 0;
        var anchor = explicitAnchor ?? panel.ItemBounds(entry.FullPath) ?? panel.CardBounds;
        var preferred = panel.ActualDirection == ExpandDirection.Left ? ExpandDirection.Left : ExpandDirection.Right;
        if (_preview == null || !_preview.IsLoaded)
        {
            _preview?.Close();
            QuickPreviewWindow? created = null;
            created = new QuickPreviewWindow(
                ShouldPanelsBeTopmost,
                allowNativeHost: !_checking,
                checkMode: _checking,
                openExternal: (win, path) => { if (!win.IsPinned) ClosePreview(); OpenFile(path); },
                requestPin: TryPinPreview,
                pinChanged: OnPreviewPinChanged,
                closeRequested: CloseSpecificPreview);
            created.Closed += (_, _) =>
            {
                if (ReferenceEquals(_preview, created)) { _preview = null; _previewOwner = null; }
                _pinnedPreviews.Remove(created);
            };
            _preview = created;
        }
        else
        {
            _preview.SetTopmostMode(ShouldPanelsBeTopmost);
        }
        _previewOwner = panel;
        _preview.ShowEntry(entry, anchor, panel.CardBounds, preferred);
        RefreshPanelBoundsCache();
        Report(I18n.F("status.quickPreviewOpened", entry.Name));
    }

    internal bool TryPinPreview(QuickPreviewWindow window)
    {
        if (window.IsPinned) return true;
        if (_preferences.MaxPinnedPreviews <= 0)
        {
            ShowItemTip(I18n.T("status.pinnedPreviewDisabled"), window.ScreenBounds.Center);
            return false;
        }
        if (_pinnedPreviews.Count >= _preferences.MaxPinnedPreviews)
        {
            ShowItemTip(I18n.F("status.pinnedPreviewLimit", _preferences.MaxPinnedPreviews), window.ScreenBounds.Center);
            return false;
        }
        if (ReferenceEquals(_preview, window))
        {
            _preview = null;
            _previewOwner = null;
        }
        if (!_pinnedPreviews.Contains(window)) _pinnedPreviews.Add(window);
        return true;
    }

    private void OnPreviewPinChanged(QuickPreviewWindow window, PinMode mode)
    {
        Report(mode == PinMode.Topmost
            ? I18n.T("status.pinnedPreviewTopmost")
            : I18n.F("status.pinnedPreviewCreated", _pinnedPreviews.Count, _preferences.MaxPinnedPreviews));
    }

    internal void CloseSpecificPreview(QuickPreviewWindow window)
    {
        if (ReferenceEquals(_preview, window))
        {
            ClosePreview();
            return;
        }
        _pinnedPreviews.Remove(window);
        try { window.Close(); } catch { }
        RefreshPanelBoundsCache();
    }

    internal void ClosePreview()
    {
        // Only closes the ephemeral quick-look preview; pinned independent windows remain open until explicitly closed.
        var preview = _preview;
        _preview = null;
        _previewOwner = null;
        if (preview != null)
        {
            try { preview.Close(); } catch { }
        }
        RefreshPanelBoundsCache();
    }

    internal void CloseAllPinnedPreviews()
    {
        foreach (var pinned in _pinnedPreviews.ToArray())
        {
            try { pinned.Close(); } catch { }
        }
        _pinnedPreviews.Clear();
        RefreshPanelBoundsCache();
    }
}
