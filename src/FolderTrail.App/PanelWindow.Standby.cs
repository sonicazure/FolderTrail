using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using FolderTrail.Core;

namespace FolderTrail;

internal sealed partial class PanelWindow
{
    private readonly AdornerDecorator _visualRoot;
    private bool _standby;
    private bool _complexInteraction;
    internal bool FromStandby { get; private set; }
    internal bool UsesPreferences(Preferences preferences) => ReferenceEquals(preferences, _preferences);
    internal bool StandbyIsClean => _standby && !_closed && !IsVisible && !Topmost
        && _watcher == null && !_refreshTimer.IsEnabled && _readCancellation == null
        && _iconCancellation == null && _initialPrefetch == null && _list.ItemsSource == null
        && State.Path.Length == 0 && _allEntries.Count == 0 && _list.Rows.Count == 0 && DesktopGestureId == 0;

    internal void PrepareHiddenPanel()
    {
        _standby = true;
        Topmost = false;
        // Keep the HWND hidden until the next idle slice.
        Left = SystemParameters.VirtualScreenLeft - Width - 64;
        Top = SystemParameters.VirtualScreenTop - Height - 64;
        new WindowInteropHelper(this).EnsureHandle();
    }

    internal void WarmRootLayout(bool firstShow = false)
    {
        if (!_standby || _closed) return;
        _applyingEntries = true;
        try
        {
            var samples = new List<FileEntry>
            {
                new FileEntry("Folder", "Folder", true, ShellIcons.For("", true)),
                new FileEntry("Sample.txt", "Sample.txt", false, ShellIcons.For("", false, true))
            };
            if (firstShow)
            {
                // Exercise WPF's first Show and actual row bindings once per process.
                // No real path, input, animation, file watcher or directory enumeration.
                IsHitTestVisible = false;
                Opacity = 0;
                ApplyEntriesSnapshot(samples, deferBackgroundWork: true);
                ShowDirectoryContent(animate: false);
                Show();
                UpdateLayout();
                Hide();
                Content = null;
                ResetRootContent();
                return;
            }
            _list.ItemsSource = samples;
            var size = new Size(_preferences.PanelWidth + 2 * ShadowMargin, CalculateNaturalHeight(2));
            _visualRoot.Measure(size);
            _visualRoot.Arrange(new Rect(size));
        }
        finally
        {
            _list.ItemsSource = null;
            _applyingEntries = false;
        }
    }

    internal void PrepareRootTitle(string path)
    {
        string name = Paths.DisplayName(path);
        if (_titleBlock.Text == name) return;
        _titleBlock.Text = name;
        Title = I18n.F("panel.title", name);
        System.Windows.Automation.AutomationProperties.SetName(_list, I18n.F("panel.listAccessible", name));
        _measuredTabWidth = _lastGeoWidth = 0;
        UpdateFolioGeometry();
    }

    // Prepare only the first viewport while the user is still gesturing or
    // hovering. Stay detached, without a watcher, selection, or Shell icon jobs.
    internal async Task StageRowsAsync(List<FileEntry> entries, Func<bool> current)
    {
        if (!_standby || _closed || entries.Count == 0 || !current()) return;
        _list.ItemsSource = entries;
        double height = CalculateNaturalHeight(entries.Count);
        double width = _preferences.PanelWidth + 2 * ShadowMargin;
        double step = _preferences.Grid ? 80 : 68;
        double slice = Math.Min(height, TabHeight + FooterHeight + 2 * ShadowMargin + 18 + step);
        while (true)
        {
            if (!current() || !_standby || _closed || !ReferenceEquals(_list.ItemsSource, entries)) return;
            _visualRoot.Measure(new Size(width, slice));
            if (slice >= height) return;
            // Give pending input and rendering priority over extending the viewport.
            await Dispatcher.Yield(DispatcherPriority.Background);
            slice = Math.Min(height, slice + step);
        }
    }

    internal void ClearStagedRows()
    {
        if (_standby && !_closed) _list.ItemsSource = null;
    }

    internal void BindPreparedPanel(LevelState state, FolderPrefetch? prefetch)
    {
        FromStandby = true;
        PrepareRootTitle(state.Path);
        State = state;
        ActualDirection = state.Direction;
        SetTopmostMode(_controller.ShouldPanelsBeTopmost);
        _initialPrefetch = prefetch;
        ApplyInitialPrefetch();
        if (!_prefetchedApplied) ClearStagedRows();
        _standby = false;
    }

    // Only reuse a fully settled, passive browse. Input, dragging, edits, pending I/O
    // or a view with selection/scroll state keep the normal close-and-dispose path.
    private bool CanReturnRoot()
        => Level == 0 && !_standby && !_complexInteraction && IsVisible && HasPresentedContent
           && Ready.IsCompleted && _prefetchedApplied && !_loading && !_readingInitialEntries
           && !_refreshPending && !_refreshTimer.IsEnabled && _refreshQueued == null
           && _readCancellation == null && _iconCancellation == null && _deferredExactIconEntries == null
           && !_scrollFeedbackPending && !_wheelAnimating && State.ScrollOffset == 0 && SelectedCount == 0
           && !_filterOpen && !_imeComposing && !_imeSessionActive && _lastImeActivityAt == 0
           && !IsInlineRenaming && !_inDragDrop && !_backgroundMenuBuilt && !IsMouseCaptureWithin
           && _activeBranch == null && _elevated && !_dropPanelHighlighted && !_selectionOverride
           && !_restoreKeyboardFocus && _list.ItemsSource != null && WindowState == WindowState.Normal;

    internal bool ParkRoot(nint previousBits)
    {
        Hide();
        if (!Native.RestoreOverlayBits(new WindowInteropHelper(this).Handle, previousBits)) return false;
        ++_animationVersion;
        MotionEngine.CancelAll(this);
        DisableMotionCache();
        Topmost = false;
        FocusManager.SetFocusedElement(this, null);
        _standby = true;
        // Reattaching on the next Show gives each visit its own Loaded and ContentRendered.
        Content = null;
        _watcher = null;
        _watcherStarted = false;
        _refreshSince = 0;
        _applyingEntries = true;
        try { _list.ItemsSource = null; }
        finally { _applyingEntries = false; }
        State = new LevelState();
        SourceRow = default;
        _physicalBounds = null;
        DesktopGestureId = 0;
        HasPresentedContent = false;
        PrepareRootTitle("");
        ResetRootContent();
        _retiring = false;
        return StandbyIsClean;
    }

    private void ResetRootContent()
    {
        _allEntries = [];
        EntryCount = 0;
        _count.Visibility = Visibility.Hidden;
        _count.Text = "";
        _emptyState.Visibility = Visibility.Collapsed;
        _contentHost.IsHitTestVisible = false;
        _contentHost.Opacity = 0;
        _naturalHeight = TabHeight + FooterHeight + 80;
        _pointerInsideCard = false;
        _prefetchedApplied = false;
        _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _readStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _readFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _exactIconsFinished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        IsHitTestVisible = true;
    }
}
