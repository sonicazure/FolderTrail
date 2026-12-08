using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FolderTrail.Core;

namespace FolderTrail;

internal static class FolderReaderChecks
{
    private const int FileCount = 6000;
    private sealed record Measurement(double Milliseconds, long AllocatedBytes);

    internal static int Run()
    {
        var checks = new List<object>();
        var performance = new List<object>();
        string reportRoot = Path.Combine(Paths.ProjectRoot, "artifacts");
        string fixture = Path.Combine(reportRoot, "folder-check-" + Guid.NewGuid().ToString("N"));
        string? error = null;
        void Check(string name, bool passed)
        {
            checks.Add(new { name, passed });
            if (!passed) throw new InvalidOperationException(name);
        }

        try
        {
            Directory.CreateDirectory(fixture);
            Paths.CheckBase = fixture;
            MeasureEnumeration(fixture, performance, Check);
            MeasureFiltering(performance, Check);
            MeasureManualOrder(performance, Check);
            CheckPersistence(fixture, Check);
        }
        catch (Exception exception) { error = exception.ToString(); }
        finally { Paths.CheckBase = null; }

        try { FileOperations.DeleteJournalDirectory(fixture, reportRoot); }
        catch (Exception exception) { error ??= exception.ToString(); }
        Paths.WriteAtomic(Path.Combine(reportRoot, "folder-checks.json"), JsonSerializer.Serialize(new
        {
            build = CheckBuild.Identity,
            recordedAtUtc = DateTimeOffset.UtcNow,
            checks,
            performance,
            error,
            note = "Median of alternating warm-cache runs. Legacy and current routines process the same inputs. Timings cover the named operations."
        }, new JsonSerializerOptions { WriteIndented = true }));
        return error == null ? 0 : 1;
    }

    private static void MeasureEnumeration(string fixture, List<object> performance, Action<string, bool> check)
    {
        string folder = Path.Combine(fixture, "entries");
        Directory.CreateDirectory(folder);
        for (int index = 1; index <= FileCount; index++)
            File.WriteAllText(Path.Combine(folder, $"项目 {index}.txt"), $"File {index}");
        Directory.CreateDirectory(Path.Combine(folder, "subfolder"));
        string hidden = Path.Combine(folder, "hidden.txt");
        File.WriteAllText(hidden, "excluded");
        File.SetAttributes(hidden, FileAttributes.Hidden);

        var baseline = ReadLegacyMetadata(folder);
        var current = FolderReader.Enumerate(folder).ToArray();
        check("directory metadata matches the original attributes, timestamps and lengths",
            baseline.OrderBy(entry => entry.Name, StringComparer.Ordinal).SequenceEqual(current.OrderBy(entry => entry.Name, StringComparer.Ordinal)));
        check("hidden entries are omitted and child folders are listed", current.Length == FileCount + 1
            && current.Any(entry => entry.Name == "subfolder" && entry.IsDirectory)
            && current.All(entry => entry.Name != "hidden.txt"));
        performance.Add(Compare("directory metadata", current.Length,
            () => ReadLegacyMetadata(folder).Length, () => FolderReader.Enumerate(folder).ToArray().Length));

        var settings = new Preferences();
        var entries = FolderReader.Read(folder, FolderSort.Capture(settings, folder), false, CancellationToken.None);
        check("full directory reader retains folder-first Windows natural sort", entries is { Count: FileCount + 1 }
            && entries[0].IsDirectory && entries[1].Name == "项目 1.txt" && entries[2].Name == "项目 2.txt");
        settings.SortDescending = true;
        entries = FolderReader.Read(folder, FolderSort.Capture(settings, folder), false, CancellationToken.None);
        check("descending order retains folders first", entries is { Count: FileCount + 1 }
            && entries[0].IsDirectory && entries[1].Name == $"项目 {FileCount}.txt");

        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        try
        {
            FolderReader.Read(folder, FolderSort.Capture(settings, folder), false, cancel.Token);
            check("directory reads honor cancellation", false);
        }
        catch (OperationCanceledException) { check("directory reads honor cancellation", true); }

        var prefetch = FolderPrefetch.Start(folder, settings);
        prefetch.Task.GetAwaiter().GetResult();
        check("completed prefetch is tied to the captured settings", prefetch.IsFreshFor(folder, settings));
        prefetch.Cancel();
        check("canceling an already completed prefetch invalidates it", !prefetch.IsFreshFor(folder, settings));
    }

    private static FolderItem[] ReadLegacyMetadata(string folder)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System
        };
        return Directory.EnumerateFileSystemEntries(folder, "*", options).Select(path =>
        {
            var attributes = File.GetAttributes(path);
            FileSystemInfo info = (attributes & FileAttributes.Directory) != 0 ? new DirectoryInfo(path) : new FileInfo(path);
            return new FolderItem(path, Path.GetFileName(path), attributes, info.LastWriteTimeUtc, info is FileInfo file ? file.Length : 0);
        }).ToArray();
    }

    private static void MeasureFiltering(List<object> performance, Action<string, bool> check)
    {
        const int count = 24000;
        string[] names = Enumerable.Range(1, count).Select(index => index % 2 == 0
            ? $"项目计划 {index:D5} draft.txt"
            : $"阅读档案 {index:D5} final.pdf").ToArray();
        string[] queries = ["x", "xm", "xmjh", "xmjh draft", "02", "02 final", "项目计划", "  ", "x-m", "不存在", "pdf .", "99 zq"];
        string?[] initials = new string?[names.Length];
        int CurrentCount()
        {
            Array.Clear(initials);
            int matches = 0;
            foreach (string word in queries)
            {
                var query = new EntryFilter.Query(word);
                for (int index = 0; index < names.Length; index++)
                {
                    if (query.Matches(names[index], ref initials[index], ChineseInitials.Resolve)) matches++;
                }
            }
            return matches;
        }

        int LegacyCount() => queries.Sum(query => names.Count(name => LegacyMatch(name, query)));
        bool equal = true;
        foreach (string word in queries)
        {
            var query = new EntryFilter.Query(word);
            for (int index = 0; index < names.Length; index++)
                equal &= query.Matches(names[index], ref initials[index], ChineseInitials.Resolve) == LegacyMatch(names[index], word);
        }
        check("compiled filters match legacy results for every filename and query", equal);
        performance.Add(Compare("sequential filename filters", names.Length * queries.Length, LegacyCount, CurrentCount));
    }

    private static bool LegacyMatch(string name, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        if (string.IsNullOrEmpty(name)) return false;
        string trimmed = query.Trim();
        if (name.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) return true;
        string initials = EntryFilter.BuildInitials(name, ChineseInitials.Resolve);
        foreach (string token in trimmed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (name.Contains(token, StringComparison.OrdinalIgnoreCase)) continue;
            var normalized = new StringBuilder(token.Length);
            foreach (char ch in token)
                if (char.IsAsciiLetterOrDigit(ch)) normalized.Append(char.ToLowerInvariant(ch));
            if (normalized.Length == 0 || !initials.Contains(normalized.ToString(), StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static void MeasureManualOrder(List<object> performance, Action<string, bool> check)
    {
        string[] current = Enumerable.Range(0, 8500).Select(number => $"file-{number:D5}.txt").ToArray();
        string[] stale = Enumerable.Range(0, 7500).Select(number => $"old-{number:D5}.txt").Concat(current.TakeLast(2)).ToArray();
        string[] moving = [current[1], current[2], current[2].ToUpperInvariant()];
        check("manual insertion handles folders refreshed after many entries disappeared",
            LegacyInsert(current, moving, stale, 0).SequenceEqual(ManualOrder.Insert(current, moving, stale, 0)));
        check("manual insertion retains case-insensitive indices and skips the moving items",
            ManualOrder.Insert(["A", "B", "C"], ["b", "B"], ["b", "c"], 0).SequenceEqual(["A", "b", "C"]));
        performance.Add(Compare("manual insertion after 7500 stale anchors", current.Length,
            () => LegacyInsert(current, moving, stale, 0).Length, () => ManualOrder.Insert(current, moving, stale, 0).Length));
        performance.Add(Compare("manual insertion with a current anchor", current.Length,
            () => LegacyInsert(current, moving, current, current.Length / 2).Length,
            () => ManualOrder.Insert(current, moving, current, current.Length / 2).Length));
    }

    private static string[] LegacyInsert(string[] current, string[] moving, string[] before, int index)
    {
        var selected = new HashSet<string>(moving, StringComparer.OrdinalIgnoreCase);
        var remaining = current.Where(name => !selected.Contains(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        string? anchor = before.Skip(Math.Clamp(index, 0, before.Length))
            .FirstOrDefault(name => !selected.Contains(name) && remaining.Contains(name, StringComparer.OrdinalIgnoreCase));
        int at = anchor == null ? remaining.Count : remaining.FindIndex(name => string.Equals(name, anchor, StringComparison.OrdinalIgnoreCase));
        remaining.InsertRange(at, moving.Distinct(StringComparer.OrdinalIgnoreCase));
        return remaining.ToArray();
    }

    private static void CheckPersistence(string fixture, Action<string, bool> check)
    {
        var background = new List<Task>();
        for (int index = 0; index < 20; index++)
            background.Add(new Preferences { LastRootPath = Path.Combine(fixture, index.ToString()) }.SaveSnapshotBackgroundAsync());
        var latest = new Preferences { LastRootPath = fixture, SortBy = "Modified" };
        latest.Save();
        Task.WaitAll(background.ToArray());
        var saved = Preferences.Load();
        check("older background saves cannot overwrite newer user settings", saved.LastRootPath == fixture && saved.SortBy == "Modified");

        using var operations = new FileOperations(path => FileOperations.IsInside(path, fixture));
        Task journaled = operations.RecordOrderUndoAsync(fixture, () => true, attach: false);
        Task cleared = operations.ClearAsync();
        Task.WaitAll(journaled, cleared);
        check("clearing undo is ordered after queued work on the same worker", operations.UndoCount == 0);
    }

    private static object Compare(string name, int items, Func<int> baseline, Func<int> current)
    {
        int expected = baseline();
        if (current() != expected) throw new InvalidOperationException("Benchmark result mismatch: " + name);
        var before = new Measurement[5];
        var after = new Measurement[5];
        for (int run = 0; run < before.Length; run++)
        {
            if (run % 2 == 0)
            {
                before[run] = Measure(baseline, expected);
                after[run] = Measure(current, expected);
            }
            else
            {
                after[run] = Measure(current, expected);
                before[run] = Measure(baseline, expected);
            }
        }

        double baselineMs = before.Select(item => item.Milliseconds).Order().ElementAt(2);
        double currentMs = after.Select(item => item.Milliseconds).Order().ElementAt(2);
        return new
        {
            name, items, samples = before.Length, baselineMs, currentMs, speedup = baselineMs / currentMs,
            baselineAllocatedBytes = before.Select(item => item.AllocatedBytes).Order().ElementAt(2),
            currentAllocatedBytes = after.Select(item => item.AllocatedBytes).Order().ElementAt(2)
        };
    }

    private static Measurement Measure(Func<int> action, int expected)
    {
        long allocatedAtStart = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        int result = action();
        var elapsed = Stopwatch.GetElapsedTime(start);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedAtStart;
        if (result != expected) throw new InvalidOperationException("Inconsistent benchmark result.");
        return new(elapsed.TotalMilliseconds, allocated);
    }
}
