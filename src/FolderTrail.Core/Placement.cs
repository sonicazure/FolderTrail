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
        double minVerticalHeight = Math.Min(size.Height, Math.Max(140, size.Width * 0.52));

        ExpandDirection[] order = preferred switch
        {
            ExpandDirection.Left => [ExpandDirection.Left, ExpandDirection.Right, ExpandDirection.Down, ExpandDirection.Up],
            ExpandDirection.Down => [ExpandDirection.Down, ExpandDirection.Up, ExpandDirection.Right, ExpandDirection.Left],
            ExpandDirection.Up => [ExpandDirection.Up, ExpandDirection.Down, ExpandDirection.Right, ExpandDirection.Left],
            _ => [ExpandDirection.Right, ExpandDirection.Left, ExpandDirection.Down, ExpandDirection.Up]
        };

        // Always anchor Up/Down outside the entire parentPanel (not inside on top of sourceRow) so child never overlaps parent.
        double verticalAlignX = parentPanel.X - chromeInset;
        ScreenRect Candidate(ExpandDirection direction, double height) => direction switch
        {
            ExpandDirection.Left => new(parentPanel.X - size.Width - gap + chromeInset, sourceRow.Y - chromeInset, size.Width, height),
            ExpandDirection.Down => new(verticalAlignX, parentPanel.Bottom + gap - chromeInset, size.Width, height),
            ExpandDirection.Up => new(verticalAlignX, parentPanel.Y - height - gap + chromeInset, size.Width, height),
            _ => new(parentPanel.Right + gap - chromeInset, sourceRow.Y - chromeInset, size.Width, height)
        };

        ScreenRect VisualCard(ScreenRect bounds) => chromeInset <= 0
            ? bounds
            : new(bounds.X + chromeInset, bounds.Y + chromeInset, Math.Max(1, bounds.Width - 2 * chromeInset), Math.Max(1, bounds.Height - 2 * chromeInset));

        bool ClearsParent(ScreenRect bounds) => !VisualCard(bounds).Intersects(parentPanel);

        // Try fitting cleanly outside parentPanel for a specific direction (shrinking height on Up/Down if needed).
        bool TryFitOutsideParent(ExpandDirection direction, out ScreenRect result)
        {
            var full = ClampHorizontalOrVertical(Candidate(direction, size.Height), direction, workArea);
            if (workArea.Contains(full) && ClearsParent(full) && !full.Intersects(sourceRow))
            {
                result = full;
                return true;
            }
            if (direction == ExpandDirection.Up)
            {
                double availableAbove = parentPanel.Y - gap - workArea.Y;
                if (availableAbove >= minVerticalHeight - 2 * chromeInset)
                {
                    double fitHeight = Math.Min(size.Height, availableAbove + chromeInset);
                    var fitted = ClampHorizontal(Candidate(ExpandDirection.Up, fitHeight), workArea);
                    if (workArea.Contains(fitted) && ClearsParent(fitted) && !fitted.Intersects(sourceRow))
                    {
                        result = fitted;
                        return true;
                    }
                }
            }
            else if (direction == ExpandDirection.Down)
            {
                double availableBelow = workArea.Bottom - (parentPanel.Bottom + gap);
                if (availableBelow >= minVerticalHeight - 2 * chromeInset)
                {
                    double fitHeight = Math.Min(size.Height, availableBelow + chromeInset);
                    var fitted = ClampHorizontal(Candidate(ExpandDirection.Down, fitHeight), workArea);
                    if (workArea.Contains(fitted) && ClearsParent(fitted) && !fitted.Intersects(sourceRow))
                    {
                        result = fitted;
                        return true;
                    }
                }
            }
            result = default;
            return false;
        }

        // 1. Preferred direction cleanly outside parentPanel (with graceful vertical shrink on Up/Down).
        if (TryFitOutsideParent(preferred, out var preferredFit))
            return new(preferredFit, preferred);

        // 2. Fallback directions that stay cleanly outside parentPanel.
        foreach (var direction in order)
        {
            if (direction == preferred) continue;
            if (TryFitOutsideParent(direction, out var fallbackFit))
                return new(fallbackFit, direction);
        }

        // 3. Tight screen fallback: keep sourceRow clear while respecting manual direction first.
        if (manual)
        {
            var clamped = Clamp(Candidate(preferred, size.Height), workArea);
            if (!clamped.Intersects(sourceRow)) return new(clamped, preferred);
        }
        foreach (var direction in order)
        {
            var clamped = Clamp(Candidate(direction, size.Height), workArea);
            if (!clamped.Intersects(sourceRow)) return new(clamped, direction);
        }

        // 4. Extreme small work area: shrink strictly above or below sourceRow.
        double below = workArea.Bottom - sourceRow.Bottom - gap;
        double above = sourceRow.Y - workArea.Y - gap;
        if (below >= above && below > 40)
            return new(new(Math.Clamp(parentPanel.X, workArea.X, Math.Max(workArea.X, workArea.Right - size.Width)), sourceRow.Bottom + gap, size.Width, Math.Min(size.Height, below)), ExpandDirection.Down);
        if (above > 40)
        {
            double height = Math.Min(size.Height, above);
            return new(new(Math.Clamp(parentPanel.X, workArea.X, Math.Max(workArea.X, workArea.Right - size.Width)), sourceRow.Y - gap - height, size.Width, height), ExpandDirection.Up);
        }
        return new(Clamp(Candidate(preferred, size.Height), workArea), preferred);
    }

    private static ScreenRect ClampHorizontalOrVertical(ScreenRect rect, ExpandDirection direction, ScreenRect area)
        => direction is ExpandDirection.Up or ExpandDirection.Down
            ? ClampHorizontal(rect, area)
            : new(rect.X, Math.Clamp(rect.Y, area.Y, Math.Max(area.Y, area.Bottom - rect.Height)), rect.Width, rect.Height);

    private static ScreenRect ClampHorizontal(ScreenRect rect, ScreenRect area)
        => new(Math.Clamp(rect.X, area.X, Math.Max(area.X, area.Right - rect.Width)), rect.Y, rect.Width, rect.Height);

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

    /// <summary>
    /// Resolves magnetic snap direction when dragging a panel's header bar relative to the drag origin.
    /// </summary>
    public static ExpandDirection? ResolveHeaderDrag(ScreenPoint downPoint, ScreenPoint currentPoint, double distanceThreshold)
    {
        double dx = currentPoint.X - downPoint.X, dy = currentPoint.Y - downPoint.Y;
        if (dx * dx + dy * dy < distanceThreshold * distanceThreshold) return null;
        return Math.Abs(dx) >= Math.Abs(dy)
            ? (dx >= 0 ? ExpandDirection.Right : ExpandDirection.Left)
            : (dy >= 0 ? ExpandDirection.Down : ExpandDirection.Up);
    }
}
