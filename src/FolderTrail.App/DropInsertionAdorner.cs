using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace FolderTrail;

internal sealed class DropInsertionAdorner(UIElement element) : Adorner(element)
{
    private static readonly DashStyle CachedDash = CreateDash();
    private Pen? _pen;

    internal Point? Start { get; set; }
    internal Point End { get; set; }

    private static DashStyle CreateDash()
    {
        var dash = new DashStyle([3, 2], 0);
        dash.Freeze();
        return dash;
    }

    protected override void OnRender(DrawingContext context)
    {
        if (Start is not { } start) return;
        _pen ??= new Pen(Palette.Accent, 2) { DashStyle = CachedDash, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        context.DrawLine(_pen, start, End);
        context.DrawEllipse(Palette.Accent, null, start, 3, 3);
        context.DrawEllipse(Palette.Accent, null, End, 3, 3);
    }
}
