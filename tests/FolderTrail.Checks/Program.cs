using System;
using System.Collections.Generic;
using FolderTrail.Core;

int passed = 0;
void Check(string name, bool condition)
{
    if (!condition) throw new InvalidOperationException("FAILED: " + name);
    Console.WriteLine("PASS " + name); passed++;
}

var session = new BrowserSession();
Check("first root opens fresh", session.VisitRoot("C:/fixture") == RootVisit.Fresh);
session.Levels[0].ScrollOffset = 14;
session.Levels[0].SelectedPaths = ["C:/fixture/project"];
session.OpenChild(0, "C:/fixture/project", ExpandDirection.Right);
session.OpenChild(1, "C:/fixture/project/draft", ExpandDirection.Left);
session.OpenChild(2, "C:/fixture/project/draft/round1", ExpandDirection.Down);
Check("four levels exist", session.Levels.Count == 4);
session.OpenChild(2, "C:/fixture/project/draft/round1", ExpandDirection.Up, true);
session.OpenChild(2, "C:/fixture/project/draft/round1", ExpandDirection.Right);
Check("hover never resets a manually chosen direction", session.Levels[3].Direction == ExpandDirection.Up && session.Levels[3].ManualDirection);
session.OpenChild(2, "C:/fixture/project/draft/round1", ExpandDirection.Left, true);
Check("crossing icon updates an already open manual branch", session.Levels[3].Direction == ExpandDirection.Left);
Check("snapshot retains manual direction", session.Snapshot()[3].ManualDirection);
Check("returning to root keeps descendants", session.VisitRoot("c:/fixture") == RootVisit.Unchanged && session.Levels.Count == 4);
session.HideForFileOpen();
Check("opening a file hides without discarding levels", session.Visibility == SessionVisibility.TemporarilyHidden && session.Levels.Count == 4);
Check("hover restores existing chain", session.VisitRoot("C:/fixture") == RootVisit.Restored);
Check("restored scrolling survives", session.Levels[0].ScrollOffset == 14);
Check("restored selection survives", session.Levels[0].SelectedPaths[0] == "C:/fixture/project");
session.OpenChild(2, "C:/fixture/project/draft/round2", ExpandDirection.Left);
Check("sibling replaces final branch", session.Levels.Count == 4 && session.Levels[3].Path.EndsWith("round2"));
Check("replacing a branch keeps earlier scroll", session.Levels[0].ScrollOffset == 14);
var beforeGesture = session.Snapshot();
session.OpenChild(0, "C:/fixture/other", ExpandDirection.Up);
Check("changing an earlier branch removes its descendants", session.Levels.Count == 2);
session.Restore(beforeGesture);
Check("gesture cancellation restores prior panels", session.Levels.Count == 4 && session.Levels[3].Path.EndsWith("round2"));
Check("gesture snapshots do not alias mutable selection", !ReferenceEquals(beforeGesture[0].SelectedPaths, session.Levels[0].SelectedPaths));
session.PruneFrom(2);
Check("lost directory keeps valid ancestors", session.Levels.Count == 2);
long undo = session.UndoBoundary;
session.Dismiss();
Check("explicit close clears chain", session.Root == null && session.Visibility == SessionVisibility.Closed);
Check("explicit close ends undo scope", session.UndoBoundary > undo);
Check("next hover begins at first level", session.VisitRoot("C:/fixture") == RootVisit.Fresh && session.Levels.Count == 1);
session.HideForFileOpen();
session.VisitRoot("C:/different");
Check("another root does not inherit hidden chain", session.Levels.Count == 1 && session.Root == "C:/different");

var area = new ScreenRect(0, 0, 1536, 912);
foreach (var point in new[] { new ScreenPoint(0, 0), new ScreenPoint(1535, 0), new ScreenPoint(0, 911), new ScreenPoint(1535, 911), new ScreenPoint(768, 456) })
{
    var tip = PointerTipPlacement.Place(point, new(300, 54), area, 18);
    Check($"tip at {point} fits inside screen", area.Contains(tip));
    Check($"tip at {point} leaves the cursor clear", !tip.Contains(point));
}
var parent = new ScreenRect(100, 100, 288, 440);
var source = new ScreenRect(104, 150, 280, 27);
var right = PanelPlacement.Place(source, parent, new(288, 440), area, ExpandDirection.Right, false, 8);
Check("right panel fits inside work area", area.Contains(right.Bounds));
Check("right panel keeps its parent entry visible", !right.Bounds.Intersects(source));
var withShadow = PanelPlacement.Place(source, parent, new(300, 452), area, ExpandDirection.Right, false, 7, 6);
Check("child header aligns to the source row with shadow inset", withShadow.Bounds.Y + 6 == source.Y);
Check("card edge has the intended gap", withShadow.Bounds.X + 6 == parent.Right + 7);
var rightEdgeParent = new ScreenRect(1200, 100, 288, 440);
var rightEdgeSource = new ScreenRect(1204, 160, 280, 27);
var fallback = PanelPlacement.Place(rightEdgeSource, rightEdgeParent, new(288, 440), area, ExpandDirection.Right, false, 8);
Check("automatic layout turns left at right screen edge", fallback.Direction == ExpandDirection.Left);
Check("automatic fallback stays on screen", area.Contains(fallback.Bounds));
Check("automatic fallback preserves source", !fallback.Bounds.Intersects(rightEdgeSource));
var turnLeft = PanelPlacement.Place(source, parent, new(288, 440), area, ExpandDirection.Left, true, 8);
Check("manual layout can overlap old space while keeping parent entry", area.Contains(turnLeft.Bounds) && !turnLeft.Bounds.Intersects(source));
foreach (double scale in new[] { 1d, 1.25, 1.5, 2d })
{
    var work = new ScreenRect(-1600 * scale, 0, 1536 * scale, 912 * scale);
    var panel = new ScreenRect(-500 * scale, 100 * scale, 288 * scale, 440 * scale);
    var row = new ScreenRect(-496 * scale, 180 * scale, 280 * scale, 27 * scale);
    foreach (var direction in Enum.GetValues<ExpandDirection>())
    {
        var result = PanelPlacement.Place(row, panel, new(288 * scale, 440 * scale), work, direction, true, 8 * scale);
        Check($"layout {scale} {direction} remains visible", work.Contains(result.Bounds));
        Check($"layout {scale} {direction} leaves parent entry clear", !result.Bounds.Intersects(row));
    }
}
Check("small movement never chooses a direction", DirectionGesture.Resolve(new(100, 100), new(100, 100), new(105, 105), 18) == null);
Check("right gesture", DirectionGesture.Resolve(new(100, 100), new(100, 100), new(150, 100), 18) == ExpandDirection.Right);
Check("crossing the icon reverses a live gesture", DirectionGesture.Resolve(new(100, 100), new(100, 100), new(40, 100), 18) == ExpandDirection.Left);
Check("up gesture", DirectionGesture.Resolve(new(100, 100), new(100, 100), new(100, 50), 18) == ExpandDirection.Up);
Check("down gesture", DirectionGesture.Resolve(new(100, 100), new(100, 100), new(100, 160), 18) == ExpandDirection.Down);
Console.WriteLine($"All {passed} checks passed.");
