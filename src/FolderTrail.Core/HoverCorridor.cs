using System;

namespace FolderTrail.Core;

/// <summary>
/// Evaluates whether the pointer is moving across a parent panel toward an already-open child panel
/// (the "safe triangle" / aiming cone), so sibling folders crossed on a diagonal path do not
/// prematurely replace the active branch.
/// </summary>
public static class HoverCorridor
{
    public static bool IsMovingTowardChild(
        ScreenPoint origin,
        ScreenPoint current,
        ScreenRect childBounds,
        ExpandDirection childDirection,
        double edgeTolerance = 12)
    {
        double dx = current.X - origin.X;
        double dy = current.Y - origin.Y;
        if (dx * dx + dy * dy < 4) return false;

        // Ensure motion actually progresses toward the child panel along its expansion axis.
        bool progressing = childDirection switch
        {
            ExpandDirection.Right => dx > 0 && current.X < childBounds.X,
            ExpandDirection.Left => dx < 0 && current.X > childBounds.Right,
            ExpandDirection.Down => dy > 0 && current.Y < childBounds.Y,
            ExpandDirection.Up => dy < 0 && current.Y > childBounds.Bottom,
            _ => false
        };
        if (!progressing) return false;

        (ScreenPoint edgeA, ScreenPoint edgeB) = childDirection switch
        {
            ExpandDirection.Right => (
                new ScreenPoint(childBounds.X, childBounds.Y - edgeTolerance),
                new ScreenPoint(childBounds.X, childBounds.Bottom + edgeTolerance)),
            ExpandDirection.Left => (
                new ScreenPoint(childBounds.Right, childBounds.Y - edgeTolerance),
                new ScreenPoint(childBounds.Right, childBounds.Bottom + edgeTolerance)),
            ExpandDirection.Down => (
                new ScreenPoint(childBounds.X - edgeTolerance, childBounds.Y),
                new ScreenPoint(childBounds.Right + edgeTolerance, childBounds.Y)),
            ExpandDirection.Up => (
                new ScreenPoint(childBounds.X - edgeTolerance, childBounds.Bottom),
                new ScreenPoint(childBounds.Right + edgeTolerance, childBounds.Bottom)),
            _ => (default, default)
        };

        return PointInTriangle(current, origin, edgeA, edgeB);
    }

    private static bool PointInTriangle(ScreenPoint p, ScreenPoint a, ScreenPoint b, ScreenPoint c)
    {
        double d1 = Cross(p, a, b);
        double d2 = Cross(p, b, c);
        double d3 = Cross(p, c, a);
        bool hasNeg = (d1 < 0) || (d2 < 0) || (d3 < 0);
        bool hasPos = (d1 > 0) || (d2 > 0) || (d3 > 0);
        return !(hasNeg && hasPos);
    }

    private static double Cross(ScreenPoint p1, ScreenPoint p2, ScreenPoint p3)
        => (p1.X - p3.X) * (p2.Y - p3.Y) - (p2.X - p3.X) * (p1.Y - p3.Y);
}
