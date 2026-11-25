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

// Cloud sync reparse point and placeholder classification
Check("plain directory has no reparse kind", CloudPolicy.Classify(CloudPolicy.AttributeDirectory, 0, true) == ReparseKind.None);
Check("plain file has no reparse kind", CloudPolicy.Classify(0x80u, 0, false) == ReparseKind.None);
Check("junction mount point is rejected as unsupported link", CloudPolicy.Classify(CloudPolicy.AttributeDirectory | CloudPolicy.AttributeReparsePoint, CloudPolicy.ReparseTagMountPoint, true) == ReparseKind.UnsupportedLink);
Check("symlink is rejected as unsupported link", CloudPolicy.Classify(CloudPolicy.AttributeDirectory | CloudPolicy.AttributeReparsePoint, CloudPolicy.ReparseTagSymlink, true) == ReparseKind.UnsupportedLink);
Check("app exec link is rejected as unsupported link", CloudPolicy.Classify(CloudPolicy.AttributeReparsePoint, 0x8000001Bu, false) == ReparseKind.UnsupportedLink);
Check("OneDrive cloud synced folder is permitted", CloudPolicy.Classify(CloudPolicy.AttributeDirectory | CloudPolicy.AttributeReparsePoint | CloudPolicy.AttributePinned, 0x9000101Au, true) == ReparseKind.CloudSynced);
Check("partially hydrated OneDrive folder with recall-on-open remains browsable", CloudPolicy.Classify(CloudPolicy.AttributeDirectory | CloudPolicy.AttributeReparsePoint | CloudPolicy.AttributeRecallOnOpen, 0x9000F01Au, true) == ReparseKind.CloudSynced);
Check("legacy OneDrive tag is recognized as cloud synced", CloudPolicy.Classify(CloudPolicy.AttributeDirectory | CloudPolicy.AttributeReparsePoint, CloudPolicy.ReparseTagOneDrive, true) == ReparseKind.CloudSynced);
Check("cloud placeholder file with recall-on-data-access is identified", CloudPolicy.Classify(CloudPolicy.AttributeReparsePoint | CloudPolicy.AttributeRecallOnDataAccess | CloudPolicy.AttributeUnpinned, 0x9000001Au, false) == ReparseKind.CloudPlaceholder);
Check("offline cloud directory is classified as placeholder", CloudPolicy.Classify(CloudPolicy.AttributeDirectory | CloudPolicy.AttributeReparsePoint | CloudPolicy.AttributeOffline, 0x9000001Au, true) == ReparseKind.CloudPlaceholder);

// Shortcut source entry tracking in BrowserSession
var shortcutSession = new BrowserSession();
shortcutSession.VisitRoot("C:/fixture");
Check("opening child through shortcut records distinct source entry", shortcutSession.OpenChild(0, "D:/projects/notes", ExpandDirection.Right, false, "C:/fixture/notes.lnk")
    && shortcutSession.Levels[1].Path == "D:/projects/notes" && shortcutSession.Levels[1].SourceEntryPath == "C:/fixture/notes.lnk");
Check("re-opening same target via another shortcut replaces the branch source", shortcutSession.OpenChild(0, "D:/projects/notes", ExpandDirection.Down, true, "C:/fixture/alias.lnk")
    && shortcutSession.Levels[1].SourceEntryPath == "C:/fixture/alias.lnk");
var shortcutSnap = shortcutSession.Snapshot();
Check("session snapshot preserves shortcut source entry", shortcutSnap[1].SourceEntryPath == "C:/fixture/alias.lnk");

// Mixed-DPI multi-monitor work areas (e.g. primary 150% + right secondary 100% with vertical offset)
var secondary100 = new ScreenRect(2880, 240, 1920, 1040);
var secParent = new ScreenRect(3000, 340, 300, 452);
var secSource = new ScreenRect(3008, 420, 284, 30);
foreach (var direction in Enum.GetValues<ExpandDirection>())
{
    var placed = PanelPlacement.Place(secSource, secParent, new(300, 452), secondary100, direction, true, 7, 6);
    Check($"mixed-dpi secondary monitor {direction} fits inside monitor work area", secondary100.Contains(placed.Bounds));
    Check($"mixed-dpi secondary monitor {direction} keeps parent entry clear", !placed.Bounds.Intersects(secSource));
}

// Safe triangle aiming corridor for diagonal pointer motion toward an open child panel
var rightChild = new ScreenRect(400, 100, 288, 440);
Check("diagonal move toward right child stays inside safe corridor", HoverCorridor.IsMovingTowardChild(new(200, 150), new(280, 220), rightChild, ExpandDirection.Right));
Check("purely vertical move down parent exits right safe corridor", !HoverCorridor.IsMovingTowardChild(new(200, 150), new(200, 240), rightChild, ExpandDirection.Right));
Check("moving away from right child exits safe corridor", !HoverCorridor.IsMovingTowardChild(new(200, 150), new(160, 180), rightChild, ExpandDirection.Right));
var leftChild = new ScreenRect(50, 100, 288, 440);
Check("diagonal move toward left child stays inside safe corridor", HoverCorridor.IsMovingTowardChild(new(460, 150), new(400, 220), leftChild, ExpandDirection.Left));
var downChild = new ScreenRect(100, 400, 288, 300);
Check("diagonal move toward down child stays inside safe corridor", HoverCorridor.IsMovingTowardChild(new(200, 220), new(240, 300), downChild, ExpandDirection.Down));
var upChild = new ScreenRect(100, 40, 288, 300);
Check("diagonal move toward up child stays inside safe corridor", HoverCorridor.IsMovingTowardChild(new(200, 440), new(240, 390), upChild, ExpandDirection.Up));

// Header drag magnetic snapping
Check("small header jitter does not redirect panel", DirectionGesture.ResolveHeaderDrag(new(300, 100), new(310, 108), 22) == null);
Check("header drag left snaps left", DirectionGesture.ResolveHeaderDrag(new(300, 100), new(260, 105), 22) == ExpandDirection.Left);
Check("header drag right snaps right", DirectionGesture.ResolveHeaderDrag(new(300, 100), new(340, 104), 22) == ExpandDirection.Right);
Check("header drag up snaps up", DirectionGesture.ResolveHeaderDrag(new(300, 100), new(305, 65), 22) == ExpandDirection.Up);
Check("header drag down snaps down", DirectionGesture.ResolveHeaderDrag(new(300, 100), new(296, 138), 22) == ExpandDirection.Down);

// Type-to-filter matcher (substring + initials + mixed alphanumeric)
Func<char, char?> mockPinyin = ch => ch switch { '研' => 'y', '究' => 'j', '计' => 'j', '划' => 'h', '项' => 'x', '目' => 'm', _ => null };
Check("empty filter matches any entry", EntryFilter.Matches("01 研究计划", "", mockPinyin));
Check("case-insensitive substring matches filename", EntryFilter.Matches("Report_2026_Final.pdf", "2026_final", mockPinyin));
Check("pinyin initials match Chinese folder name", EntryFilter.Matches("01 研究计划", "yjjh", mockPinyin));
Check("mixed digits and pinyin initials match entry", EntryFilter.Matches("01 研究计划", "01yj", mockPinyin));
Check("space-separated multi-token query matches across name and initials", EntryFilter.Matches("01 研究计划", "01 jh", mockPinyin));
Check("far-apart non-contiguous initials do not produce noisy matches", !EntryFilter.Matches("01 研究计划", "yh", mockPinyin));
Check("unrelated filter query does not match", !EntryFilter.Matches("01 项目资料", "yjjh", mockPinyin));

// 1.2.1 Up/Down placement clears the entire parent panel (no overlap, auto vertical shrink when space above/below is tighter)
var lowerParent = new ScreenRect(400, 500, 288, 360);
var lowerRow = new ScreenRect(408, 560, 272, 32);
var upClear = PanelPlacement.Place(lowerRow, lowerParent, new(300, 320), area, ExpandDirection.Up, true, 7, 6);
Check("upward expansion clears entire parent panel without overlapping it", upClear.Direction == ExpandDirection.Up && area.Contains(upClear.Bounds) && (upClear.Bounds.Bottom - 6) <= lowerParent.Y);
var tightParent = new ScreenRect(400, 260, 288, 400);
var tightRow = new ScreenRect(408, 320, 272, 32);
var upShrunk = PanelPlacement.Place(tightRow, tightParent, new(300, 440), area, ExpandDirection.Up, true, 7, 6);
Check("upward expansion shrinks height gracefully instead of overlapping parent panel", upShrunk.Direction == ExpandDirection.Up && area.Contains(upShrunk.Bounds) && (upShrunk.Bounds.Bottom - 6) <= tightParent.Y);
var upperParent = new ScreenRect(400, 60, 288, 360);
var upperRow = new ScreenRect(408, 120, 272, 32);
var downClear = PanelPlacement.Place(upperRow, upperParent, new(300, 320), area, ExpandDirection.Down, true, 7, 6);
Check("downward expansion clears entire parent panel without overlapping it", downClear.Direction == ExpandDirection.Down && area.Contains(downClear.Bounds) && (downClear.Bounds.Y + 6) >= upperParent.Bottom);

Console.WriteLine($"All {passed} checks passed.");
