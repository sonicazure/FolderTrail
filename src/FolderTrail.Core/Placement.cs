using System;
using System.Collections.Generic;

namespace FolderTrail.Core;

public enum ExpandDirection { Right, Left, Down, Up }

public readonly record struct ScreenPoint(double X, double Y);
public readonly record struct ScreenSize(double Width, double Height);
public readonly record struct ScreenRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;
    public ScreenPoint Center => new(X + Width / 2, Y + Height / 2);
    public bool Contains(ScreenPoint point) => point.X >= X && point.X < Right && point.Y >= Y && point.Y < Bottom;
    public bool Contains(ScreenRect other) => other.X >= X && other.Y >= Y && other.Right <= Right && other.Bottom <= Bottom;
    public bool Intersects(ScreenRect other) => X < other.Right && Right > other.X && Y < other.Bottom && Bottom > other.Y;
}

public readonly record struct PlacementResult(ScreenRect Bounds, ExpandDirection Direction);

public static class PanelPlacement
{
    public static PlacementResult Place(ScreenRect sourceRow, ScreenRect parentPanel,
        ScreenSize size, ScreenRect workArea, ExpandDirection preferred, bool manual, double gap, double chromeInset = 0)
    {
        size = new(Math.Min(size.Width, workArea.Width), Math.Min(size.Height, workArea.Height));
        ExpandDirection[] order = preferred switch
        {
            ExpandDirection.Left => [ExpandDirection.Left, ExpandDirection.Right, ExpandDirection.Down, ExpandDirection.Up],
            ExpandDirection.Down => [ExpandDirection.Down, ExpandDirection.Up, ExpandDirection.Right, ExpandDirection.Left],
            ExpandDirection.Up => [ExpandDirection.Up, ExpandDirection.Down, ExpandDirection.Right, ExpandDirection.Left],
            _ => [ExpandDirection.Right, ExpandDirection.Left, ExpandDirection.Down, ExpandDirection.Up]
        };

        ScreenRect Candidate(ExpandDirection direction) => direction switch
        {
            ExpandDirection.Left => new(parentPanel.X - size.Width - gap + chromeInset, sourceRow.Y - chromeInset, size.Width, size.Height),
            ExpandDirection.Down => new(sourceRow.X - chromeInset, sourceRow.Bottom + gap - chromeInset, size.Width, size.Height),
            ExpandDirection.Up => new(sourceRow.X - chromeInset, sourceRow.Y - size.Height - gap + chromeInset, size.Width, size.Height),
            _ => new(parentPanel.Right + gap - chromeInset, sourceRow.Y - chromeInset, size.Width, size.Height)
        };

        if (manual)
        {
            var clamped = Clamp(Candidate(preferred), workArea);
            if (!clamped.Intersects(sourceRow)) return new(clamped, preferred);
        }
        foreach (var direction in order)
        {
            var candidate = Candidate(direction);
            if (workArea.Contains(candidate) && !candidate.Intersects(sourceRow)) return new(candidate, direction);
        }
        foreach (var direction in order)
        {
            var clamped = Clamp(Candidate(direction), workArea);
            if (!clamped.Intersects(sourceRow)) return new(clamped, direction);
        }
        // A very small work area must still leave the source row visible.
        double below = workArea.Bottom - sourceRow.Bottom - gap;
        double above = sourceRow.Y - workArea.Y - gap;
        if (below >= above && below > 40)
            return new(new(workArea.X, sourceRow.Bottom + gap, size.Width, Math.Min(size.Height, below)), ExpandDirection.Down);
        if (above > 40)
        {
            double height = Math.Min(size.Height, above);
            return new(new(workArea.X, sourceRow.Y - gap - height, size.Width, height), ExpandDirection.Up);
        }
        return new(Clamp(Candidate(preferred), workArea), preferred);
    }

    private static ScreenRect Clamp(ScreenRect rect, ScreenRect area) => new(
        Math.Clamp(rect.X, area.X, Math.Max(area.X, area.Right - rect.Width)),
        Math.Clamp(rect.Y, area.Y, Math.Max(area.Y, area.Bottom - rect.Height)), rect.Width, rect.Height);
}

public static class PointerTipPlacement
{
    public static ScreenRect Place(ScreenPoint pointer, ScreenSize size, ScreenRect area, double gap)
    {
        double width = Math.Min(size.Width, area.Width), height = Math.Min(size.Height, area.Height);
        double x = pointer.X + gap, y = pointer.Y + gap;
        if (x + width > area.Right) x = pointer.X - width - gap;
        if (y + height > area.Bottom) y = pointer.Y - height - gap;
        return new(Math.Clamp(x, area.X, area.Right - width), Math.Clamp(y, area.Y, area.Bottom - height), width, height);
    }
}

public static class DirectionGesture
{
    public static ExpandDirection? Resolve(ScreenPoint iconCenter, ScreenPoint downPoint,
        ScreenPoint currentPoint, double distanceThreshold)
    {
        double moveX = currentPoint.X - downPoint.X, moveY = currentPoint.Y - downPoint.Y;
        if (moveX * moveX + moveY * moveY < distanceThreshold * distanceThreshold) return null;
        double x = currentPoint.X - iconCenter.X, y = currentPoint.Y - iconCenter.Y;
        if (Math.Max(Math.Abs(x), Math.Abs(y)) < distanceThreshold / 2) return null;
        return Math.Abs(x) >= Math.Abs(y)
            ? (x >= 0 ? ExpandDirection.Right : ExpandDirection.Left)
            : (y >= 0 ? ExpandDirection.Down : ExpandDirection.Up);
    }
}
