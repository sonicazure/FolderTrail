using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace FolderTrail;

internal readonly record struct FolioShapes(
    StreamGeometry Outer,
    StreamGeometry InnerRim,
    StreamGeometry PinArc,
    double TabWidth,
    double TabHeight);

internal static class FolioGeometry
{
    internal const double DefaultTabHeight = 30;
    internal const double OuterRadius = 13;
    internal const double TabRadius = 10;
    internal const double ShoulderWidth = 22;
    internal const double PillReserveWidth = 96;
    internal const double MinTabWidth = 86;

    internal static double MeasureTabWidth(string title, double panelWidth, FontFamily fontFamily, double fontSize, FontWeight fontWeight, double pixelsPerDip)
    {
        double maxTab = Math.Max(MinTabWidth, panelWidth - PillReserveWidth);
        if (string.IsNullOrWhiteSpace(title)) return Math.Min(110, maxTab);

        var formatted = new FormattedText(
            title,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(fontFamily, FontStyles.Normal, fontWeight, FontStretches.Normal),
            fontSize,
            Brushes.Black,
            Math.Max(1.0, pixelsPerDip));

        // 12px left pad + 6.5px status dot + 7px gap + text width + 16px right breathing room.
        double ideal = Math.Ceiling(formatted.WidthIncludingTrailingWhitespace) + 42;
        return Math.Clamp(ideal, MinTabWidth, maxTab);
    }

    internal static FolioShapes Build(
        double width,
        double height,
        double requestedTabWidth,
        double tabHeight = DefaultTabHeight,
        double outerRadius = OuterRadius,
        double tabRadius = TabRadius,
        double shoulder = ShoulderWidth)
    {
        double w = Math.Max(160, width);
        double h = Math.Max(tabHeight + outerRadius * 2 + 8, height);
        double maxTab = Math.Max(MinTabWidth, w - PillReserveWidth);
        double tw = Math.Clamp(requestedTabWidth, MinTabWidth, maxTab);
        double rOuter = Math.Min(outerRadius, (h - tabHeight) / 2.2);
        double rTab = Math.Min(tabRadius, tabHeight / 2.4);
        double sWidth = Math.Min(shoulder, Math.Max(12, w - tw - rOuter - 8));

        const double x0 = 0.5;
        const double y0 = 0.5;
        double x1 = w - 0.5;
        double y1 = h - 0.5;
        double th = tabHeight + 0.5;
        double sEnd = tw + sWidth;

        // 1. Single continuous closed silhouette: left-top folder tab -> smooth S-curve shoulder -> main rounded body.
        var outer = new StreamGeometry();
        using (var ctx = outer.Open())
        {
            ctx.BeginFigure(new Point(x0, y0 + rTab), isFilled: true, isClosed: true);
            ctx.QuadraticBezierTo(new Point(x0, y0), new Point(x0 + rTab, y0), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(new Point(tw - rTab, y0), isStroked: true, isSmoothJoin: true);
            ctx.BezierTo(
                new Point(tw + 2.0, y0),
                new Point(tw + 6.0, th),
                new Point(sEnd, th),
                isStroked: true,
                isSmoothJoin: true);
            ctx.LineTo(new Point(x1 - rOuter, th), isStroked: true, isSmoothJoin: true);
            ctx.QuadraticBezierTo(new Point(x1, th), new Point(x1, th + rOuter), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(new Point(x1, y1 - rOuter), isStroked: true, isSmoothJoin: true);
            ctx.QuadraticBezierTo(new Point(x1, y1), new Point(x1 - rOuter, y1), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(new Point(x0 + rOuter, y1), isStroked: true, isSmoothJoin: true);
            ctx.QuadraticBezierTo(new Point(x0, y1), new Point(x0, y1 - rOuter), isStroked: true, isSmoothJoin: true);
        }
        outer.Freeze();

        // 2. Top 1px directional rim highlight along the lit upper edge.
        var rim = new StreamGeometry();
        using (var ctx = rim.Open())
        {
            ctx.BeginFigure(new Point(x0 + 1.2, y0 + rTab), isFilled: false, isClosed: false);
            ctx.QuadraticBezierTo(new Point(x0 + 1.2, y0 + 1.2), new Point(x0 + rTab, y0 + 1.2), isStroked: true, isSmoothJoin: true);
            ctx.LineTo(new Point(tw - rTab, y0 + 1.2), isStroked: true, isSmoothJoin: true);
            ctx.BezierTo(
                new Point(tw + 1.5, y0 + 1.2),
                new Point(tw + 5.5, th + 1.1),
                new Point(sEnd, th + 1.1),
                isStroked: true,
                isSmoothJoin: true);
            ctx.LineTo(new Point(x1 - rOuter, th + 1.1), isStroked: true, isSmoothJoin: true);
            ctx.QuadraticBezierTo(new Point(x1 - 1.2, th + 1.1), new Point(x1 - 1.2, th + rOuter), isStroked: true, isSmoothJoin: true);
        }
        rim.Freeze();

        // 3. Subtle accent light bar across the top edge of the tab when pinned topmost.
        var pinArc = new StreamGeometry();
        using (var ctx = pinArc.Open())
        {
            double startX = x0 + rTab;
            double endX = Math.Max(startX + 12, tw - rTab - 1.5);
            ctx.BeginFigure(new Point(startX, y0 + 1.5), isFilled: false, isClosed: false);
            ctx.LineTo(new Point(endX, y0 + 1.5), isStroked: true, isSmoothJoin: true);
        }
        pinArc.Freeze();

        return new FolioShapes(outer, rim, pinArc, tw, tabHeight);
    }
}
