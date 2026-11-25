using System;
using System.Collections.Generic;

namespace FolderTrail.Core;

public enum SessionVisibility { Closed, Visible, TemporarilyHidden }
public enum RootVisit { Fresh, Unchanged, Restored }

public sealed class LevelState
{
    public string Path { get; set; } = "";
    public string? SourceEntryPath { get; set; }
    public ExpandDirection Direction { get; set; }
    public bool ManualDirection { get; set; }
    public double ScrollOffset { get; set; }
    public string[] SelectedPaths { get; set; } = [];
    public LevelState Copy() => new() { Path = Path, SourceEntryPath = SourceEntryPath, Direction = Direction, ManualDirection = ManualDirection, ScrollOffset = ScrollOffset, SelectedPaths = (string[])SelectedPaths.Clone() };
}

public sealed class BrowserSession
{
    public List<LevelState> Levels { get; } = [];
    public SessionVisibility Visibility { get; private set; }
    public long UndoBoundary { get; private set; }
    public string? Root => Levels.Count > 0 ? Levels[0].Path : null;

    public RootVisit VisitRoot(string path)
    {
        if (string.Equals(Root, path, StringComparison.OrdinalIgnoreCase))
        {
            if (Visibility == SessionVisibility.TemporarilyHidden)
            {
                Visibility = SessionVisibility.Visible;
                return RootVisit.Restored;
            }
            return RootVisit.Unchanged;
        }
        Dismiss();
        Levels.Add(new() { Path = path });
        Visibility = SessionVisibility.Visible;
        return RootVisit.Fresh;
    }

    public bool OpenChild(int parentIndex, string path, ExpandDirection direction, bool manual = false, string? sourceEntryPath = null)
    {
        if (parentIndex < 0 || parentIndex >= Levels.Count) throw new ArgumentOutOfRangeException(nameof(parentIndex));
        int index = parentIndex + 1;
        string effectiveSource = string.IsNullOrEmpty(sourceEntryPath) ? path : sourceEntryPath;
        if (index < Levels.Count && string.Equals(Levels[index].Path, path, StringComparison.OrdinalIgnoreCase)
            && string.Equals(Levels[index].SourceEntryPath ?? Levels[index].Path, effectiveSource, StringComparison.OrdinalIgnoreCase))
        {
            if (manual || !Levels[index].ManualDirection)
            {
                Levels[index].Direction = direction;
                Levels[index].ManualDirection = manual;
            }
            return false;
        }
        PruneFrom(index);
        Levels.Add(new() { Path = path, SourceEntryPath = effectiveSource, Direction = direction, ManualDirection = manual });
        Visibility = SessionVisibility.Visible;
        return true;
    }

    public void HideForFileOpen()
    {
        if (Levels.Count > 0) Visibility = SessionVisibility.TemporarilyHidden;
    }

    public void Dismiss()
    {
        Levels.Clear();
        Visibility = SessionVisibility.Closed;
        UndoBoundary++;
    }

    public void PruneFrom(int index)
    {
        if (index < Levels.Count) Levels.RemoveRange(index, Levels.Count - index);
        if (Levels.Count == 0) Visibility = SessionVisibility.Closed;
    }

    public List<LevelState> Snapshot() => Levels.ConvertAll(level => level.Copy());

    public void Restore(List<LevelState> snapshot)
    {
        Levels.Clear();
        Levels.AddRange(snapshot.ConvertAll(level => level.Copy()));
        Visibility = Levels.Count == 0 ? SessionVisibility.Closed : SessionVisibility.Visible;
    }
}
