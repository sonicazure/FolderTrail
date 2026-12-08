using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using FolderTrail.Core;

namespace FolderTrail;

internal sealed partial class BrowserController
{
    private async Task RunBrowsingPipelineChecksAsync(Action<string, bool> check)
    {
        var anchor = new ScreenRect(300, 240, 48, 48);
        string fixture = Path.Combine(Paths.DemoRoot, "browse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(fixture);
        string first = Path.Combine(fixture, "项目计划2.txt");
        string second = Path.Combine(fixture, "项目计划10.txt");
        string arrival = Path.Combine(fixture, "归档资料.txt");
        string large = Path.Combine(Paths.DemoRoot, "browse-large-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(large);
        for (int index = 1; index <= 1000; index++)
            File.WriteAllText(Path.Combine(large, $"条目 {index:D4}.txt"), "virtualized entry");
        File.WriteAllText(first, "2");
        File.WriteAllText(second, "10");

        var previous = _preferences;
        try
        {
            foreach (bool grid in new[] { false, true })
            {
                var settings = previous.Copy();
                settings.Grid = grid;
                settings.SortBy = "Name";
                settings.SortDescending = true;
                Dismiss(immediate: true);
                Configure(settings);
                File.Delete(arrival);

                var staleSettings = settings.Copy();
                staleSettings.SortDescending = false;
                var prefetched = FolderPrefetch.Start(fixture, staleSettings);
                await prefetched.Task.WaitAsync(TimeSpan.FromSeconds(5));
                OpenRoot(fixture, anchor, ExpandDirection.Right, manual: true, prefetched: prefetched);
                var panel = _windows.Single();
                await panel.Ready.WaitAsync(TimeSpan.FromSeconds(5));
                check($"grid={grid}: current sorting wins over a prefetched snapshot", panel.EntryNames.SequenceEqual(["项目计划10.txt", "项目计划2.txt"]));

                panel.AppendFilterText("xmjh 2");
                check($"grid={grid}: mixed Pinyin and literal filter matches one entry", panel.EntryNames.SequenceEqual(["项目计划2.txt"]));
                panel.ClearFilter();
                check($"grid={grid}: clearing filter restores both entries", panel.EntryCount == 2 && panel.FilteredCount == 2);

                await Task.Delay(250);
                panel.SetCheckSelection(first, 0);
                File.WriteAllText(arrival, "fixture");
                long deadline = Environment.TickCount64 + 4000;
                while (panel.EntryCount < 3 && Environment.TickCount64 < deadline)
                    await Task.Delay(30);
                check($"grid={grid}: watcher refreshes visible rows after a file arrives", panel.EntryFor(arrival) != null && panel.EntryCount == 3);
                check($"grid={grid}: watcher refresh preserves the selection", panel.SelectedEntry?.FullPath == first);
                check($"grid={grid}: Space preview can open the selected text file", TogglePreviewFor(panel, panel.SelectedEntry));
                await PreviewWindow!.LoadFinished.WaitAsync(TimeSpan.FromSeconds(5));
                check($"grid={grid}: quick preview reads text from the selected file", PreviewWindow.PreviewKind == "Text"
                    && PreviewWindow.CurrentPath == first);
                ClosePreview();

                OpenRoot(large, anchor, ExpandDirection.Right, manual: true);
                var largePanel = _windows.Single();
                await largePanel.Ready.WaitAsync(TimeSpan.FromSeconds(5));
                largePanel.EnsureEntryVisible(largePanel.LastEntryPath);
                check($"grid={grid}: a thousand-entry view keeps its viewport virtualized",
                    largePanel.EntryCount == 1000 && largePanel.ScrollableHeight > 0
                    && largePanel.ItemBounds(largePanel.LastEntryPath) != null && largePanel.RealizedEntryCount < 80);
            }
        }
        finally
        {
            Dismiss(immediate: true);
            Configure(previous);
            FileOperations.DeleteJournalDirectory(fixture, Paths.DemoRoot);
            FileOperations.DeleteJournalDirectory(large, Paths.DemoRoot);
        }
    }
}
