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
    private async Task ShowLoadingMessageIfSlowAsync()
    {
        await Task.Delay(LoadingMessageDelayMilliseconds);
        if (_closed || _retiring || !_readingInitialEntries) return;
        _count.Text = I18n.T("panel.loading");
        _count.Visibility = Visibility.Visible;
    }

    private double CalculateNaturalHeight(int entryCount)
    {
        double body = entryCount == 0
            ? 96
            : _preferences.Grid
                ? Math.Ceiling(entryCount / (double)_preferences.GridColumns) * 80
                : entryCount * 35;
        return Math.Min(_preferences.PanelMaxHeight, TabHeight + FooterHeight + body + 16) + 2 * ShadowMargin;
    }

    private void RestoreSelection(List<FileEntry> entries, string[] paths)
    {
        if (paths.Length == 0) return;
        var selected = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            if (selected.Contains(entry.FullPath)) _list.SelectedItems.Add(entry);
        }
    }

    private void ApplyEntriesSnapshot(List<FileEntry> entries, bool deferBackgroundWork)
    {
        string[] selected = State.SelectedPaths;
        _allEntries = entries;
        var visibleEntries = FilterEntries(entries);
        _applyingEntries = true;
        try
        {
            _list.ItemsSource = visibleEntries;
            EntryCount = entries.Count;
            RestoreSelection(visibleEntries, selected);
        }
        finally { _applyingEntries = false; _selectionOverride = false; }
        if (_filterOpen)
        {
            _syncingFilterBox = true;
            try { _filterBox.Text = _filterQuery; }
            finally { _syncingFilterBox = false; }
            _filterPlaceholder.Visibility = _filterQuery.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _filterCount.Text = _filterQuery.Length == 0 ? I18n.F("panel.filterCount.all", entries.Count) : visibleEntries.Count == 0 ? I18n.T("panel.filterCount.none") : $"{visibleEntries.Count}/{entries.Count}";
            _filterBar.Visibility = Visibility.Visible;
        }
        if (deferBackgroundWork)
            ScheduleDeferredExactIconLoading(entries);
        else
            StartExactIconLoading(entries);
        _naturalHeight = CalculateNaturalHeight(entries.Count);
        UpdateEmptyState(visibleEntries.Count);
        UpdateSelectionFeedback();
    }

    internal async Task ReloadAsync()
    {
        if (_closed || _retiring) return;
        if ((_controller.InteractionPaused || !IsVisible) && _list.ItemsSource != null) { _refreshPending = true; return; }
        if (_loading) { _refreshPending = true; return; }
        _refreshPending = false; _refreshSince = 0;
        RememberKeyboardFocus();
        if (!_selectionOverride) CaptureState();
        _loading = true;
        using var cancellation = new CancellationTokenSource();
        _readCancellation = cancellation; ReadCancelled = false;
        _readFinished = new(TaskCreationOptions.RunContinuationsAsynchronously); _readStarted.TrySetResult();
        var token = cancellation.Token;
        var prefetch = _initialPrefetch;
        _initialPrefetch = null;
        bool initial = _list.ItemsSource == null;
        long readStartedAt = initial && DesktopGestureId != 0 ? Environment.TickCount64 : 0;
        if (initial)
        {
            _readingInitialEntries = true;
            _ = ShowLoadingMessageIfSlowAsync();
        }
        try
        {
            string path = State.Path;
            var sort = FolderSort.Capture(_preferences, path);
            bool testOnly = _preferences.TestOnly;
            int checkDelay = _controller.Checking ? CheckReadDelayMilliseconds : 0;
            List<FileEntry>? entries = null;
            if (prefetch != null && prefetch.IsFreshFor(path, _preferences))
            {
                entries = await prefetch.Task.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (!prefetch.IsFreshFor(path, _preferences))
                {
                    sort = FolderSort.Capture(_preferences, path);
                    testOnly = _preferences.TestOnly;
                    entries = null;
                }
            }
            else prefetch?.Cancel();

            entries ??= await Task.Run(() => FolderReader.Read(path, sort, testOnly, token, checkDelay), token);
            _readingInitialEntries = false;
            if (_closed || _retiring) return;
            if (entries == null)
            {
                _controller.CheckMissingDirectories();
                return;
            }
            long readFinishedAt = readStartedAt != 0 ? Environment.TickCount64 : 0;
            // A cold panel slides out with its title visible. Apply the first resize only
            // once that slide settles, so directory enumeration never interrupts the motion.
            if (initial && _openingSlide is { } opening)
                await opening.Task.WaitAsync(token);
            if (_closed || _retiring) return;
            if (sort != FolderSort.Capture(_preferences, path) || testOnly != _preferences.TestOnly ||
                (_controller.InteractionPaused && _list.ItemsSource != null))
            {
                _refreshPending = true;
                return;
            }
            // Reads can be slow. Use the latest visible selection and scroll, rather than the snapshot from read start.
            if (!_selectionOverride) CaptureState();
            double offset = State.ScrollOffset;
            long layoutStartedAt = readStartedAt != 0 ? Environment.TickCount64 : 0;
            ApplyEntriesSnapshot(entries, deferBackgroundWork: initial || (_revealing && !_controller.Checking));
            // Set the final native bounds before laying out the first rows.
            if (initial) _controller.PanelResized(this);
            await Dispatcher.InvokeAsync(() =>
            {
                if (_closed || _retiring) return;
                if (!initial) _list.UpdateLayout();
                FindScroll()?.ScrollToVerticalOffset(offset);
                UpdateBranchHighlight();
            }, DispatcherPriority.Loaded, token);
            if (!_closed && !_retiring)
            {
                if (initial)
                {
                    ShowDirectoryContent(animate: true);
                    _ = Dispatcher.BeginInvoke(new Action(OnRevealSettled), DispatcherPriority.Background);
                    if (readStartedAt != 0)
                        Paths.TraceInput($"Gesture {DesktopGestureId}: rows shown, readMs={readFinishedAt - readStartedAt}, layoutMs={Environment.TickCount64 - layoutStartedAt}, entries={entries.Count}.");
                }
                else _controller.PanelResized(this);
                if (_restoreKeyboardFocus && IsActive && (_list.IsKeyboardFocusWithin || Keyboard.FocusedElement == null || ReferenceEquals(Keyboard.FocusedElement, this)))
                {
                    var focused = _list.SelectedItem;
                    FocusWithoutChangingSelection(focused == null ? null : _list.ItemContainerGenerator.ContainerFromItem(focused) as ListBoxItem, true);
                }
                _restoreKeyboardFocus = false;
            }
        }
        catch (Exception) when (cancellation.IsCancellationRequested) { prefetch?.Cancel(); ReadCancelled = true; }
        catch (Exception error)
        {
            if (!_closed && !_retiring)
            {
                if (initial && _list.ItemsSource != null)
                {
                    ShowDirectoryContent(animate: false);
                    OnRevealSettled();
                }
                _count.Text = I18n.T("panel.readError");
                _count.Visibility = Visibility.Visible;
            }
            Paths.Log("Read folder: " + error.Message);
        }
        finally { _loading = false; _readingInitialEntries = false; _readCancellation = null; _readFinished.TrySetResult(); if (!_selectionOverride) CaptureState(); if (_refreshPending && !_controller.InteractionPaused) QueueRefresh(); }
    }
    private void CancelIconLoading()
    {
        try { _iconCancellation?.Cancel(); } catch (ObjectDisposedException) { }
        _deferredExactIconEntries = null;
        _deferredExactIconsTcs?.TrySetResult();
        _deferredExactIconsTcs = null;
    }
    private void ScheduleDeferredExactIconLoading(List<FileEntry> entries)
    {
        CancelIconLoading();
        _exactIconsFinished.TrySetResult();
        if (!entries.Any(entry => entry.NeedsExactIcon)) return;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _exactIconsFinished = done;
        _deferredExactIconsTcs = done;
        _deferredExactIconEntries = entries;
    }
    private void StartExactIconLoading(List<FileEntry> entries, TaskCompletionSource? existingDone = null)
    {
        if (existingDone == null)
        {
            CancelIconLoading();
            _exactIconsFinished.TrySetResult();
        }
        var targets = entries.Where(entry => entry.NeedsExactIcon).ToArray();
        if (targets.Length == 0) { existingDone?.TrySetResult(); return; }
        var done = existingDone ?? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _exactIconsFinished = done;
        var cts = new CancellationTokenSource();
        _iconCancellation = cts;
        _ = LoadExactIconsAsync(targets, cts, done);
    }
    private async Task LoadExactIconsAsync(FileEntry[] targets, CancellationTokenSource cts, TaskCompletionSource done)
    {
        var token = cts.Token;
        try
        {
            foreach (var entry in targets)
            {
                if (_closed || _retiring || token.IsCancellationRequested) break;
                var exact = await ShellIcons.ForExactAsync(entry.FullPath, entry.Modified, token);
                if (exact != null && !_closed && !_retiring && !token.IsCancellationRequested)
                    entry.Icon = exact;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { Paths.Log("Exact icons: " + error.Message); }
        finally
        {
            if (ReferenceEquals(_iconCancellation, cts)) _iconCancellation = null;
            cts.Dispose();
            done.TrySetResult();
        }
    }

    internal void ResumeRefresh() { if (_refreshPending) { _refreshSince = Environment.TickCount64 - 1000; QueueRefresh(); } }
    internal void ApplyChanges(IEnumerable<ShellChange> changes, bool selectArrivals = true)
    {
        var arriving = new List<string>();
        foreach (var change in changes)
        {
            if (change.Actual == null || change.Action == FileAction.Recycle) continue;
            if (FileOperations.Same(Path.GetDirectoryName(change.Actual), State.Path)) arriving.Add(change.Actual);
            if (change.Action != FileAction.Copy && change.Action != FileAction.NewFolder) State.SelectedPaths = State.SelectedPaths.Select(path => FileOperations.Same(path, change.Original) ? change.Actual : path).ToArray();
        }
        if (selectArrivals && arriving.Count > 0) State.SelectedPaths = arriving.ToArray();
        _selectionOverride = true;
    }
    private void EnsureWatcherStarted()
    {
        if (_watcherStarted || _closed || _retiring) return;
        _watcherStarted = true;
        StartWatcher();
    }
    private void StartWatcher()
    {
        if (_closed || _retiring) return;
        try
        {
            _watcher = new FileSystemWatcher(State.Path) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite, IncludeSubdirectories = false };
            FileSystemEventHandler changed = (_, _) => QueueRefresh(); _watcher.Created += changed; _watcher.Deleted += changed; _watcher.Changed += changed;
            _watcher.Renamed += (_, args) =>
            {
                if (!_closed) Dispatcher.BeginInvoke(() => { if (!_closed) { var change = new ShellChange(FileAction.Rename, args.OldFullPath, args.FullPath, null, 0); _controller.ObserveRename(change); ApplyChanges([change], false); } QueueRefresh(); });
            };
            _watcher.Error += (_, _) => QueueRefresh(); _watcher.EnableRaisingEvents = true;
        }
        catch (Exception error) { Paths.Log("Watcher: " + error.Message); }
    }
    private void QueueRefresh()
    {
        if (_closed || _retiring || Interlocked.Exchange(ref _refreshQueued, 1) != 0) return;
        Dispatcher.BeginInvoke(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            if (_closed || _retiring) return;
            _refreshPending = true;
            if (!IsVisible) return;
            long now = Environment.TickCount64;
            if (_refreshSince == 0) _refreshSince = now;
            // Quiet bursts settle for 180 ms; continuous updates must still appear within about a second.
            _refreshTimer.Stop();
            _refreshTimer.Interval = TimeSpan.FromMilliseconds(Math.Min(180, Math.Max(10, 1000 - (now - _refreshSince))));
            _refreshTimer.Start();
        });
    }
}
