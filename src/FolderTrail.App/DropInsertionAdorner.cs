using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace FolderTrail;

internal sealed class DropInsertionAdorner(UIElement element) : Adorner(element)
{
    internal Point? Start { get; set; }
    internal Point End { get; set; }
    protected override void OnRender(DrawingContext context)
    {
        if (Start is not { } start) return;
        var pen = new Pen(Palette.Accent, 2) { DashStyle = new DashStyle([3, 2], 0), StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        context.DrawLine(pen, start, End);
        context.DrawEllipse(Palette.Accent, null, start, 3, 3);
        context.DrawEllipse(Palette.Accent, null, End, 3, 3);
    }
}
