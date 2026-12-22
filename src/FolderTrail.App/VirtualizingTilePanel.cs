using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace FolderTrail;

// Fixed four-column tiles, realizing only the viewport and one cached row on either side.
internal sealed class VirtualizingTilePanel : VirtualizingPanel, IScrollInfo
{
    private const int Columns = 4;
    private const double RowHeight = 80;
    private Size _extent, _viewport;
    private double _offset;
    private int _firstRealizedIndex;
    public VirtualizingTilePanel() => ClipToBounds = true;
    protected override Size MeasureOverride(Size available)
    {
        var owner = ItemsControl.GetItemsOwner(this);
        if (owner == null) return new();
        double width = double.IsFinite(available.Width) ? available.Width : Math.Max(1, owner.ActualWidth);
        double height = double.IsFinite(available.Height) ? available.Height : 320;
        var extent = new Size(width, Math.Ceiling(owner.Items.Count / (double)Columns) * RowHeight);
        var viewport = new Size(width, height);
        double offset = Math.Clamp(_offset, 0, Math.Max(0, extent.Height - height));
        bool changed = extent != _extent || viewport != _viewport || offset != _offset;
        _extent = extent; _viewport = viewport; _offset = offset;
        if (changed) ScrollOwner?.InvalidateScrollInfo();
        int first = Math.Max(0, (int)(_offset / RowHeight) - 1) * Columns;
        int last = Math.Min(owner.Items.Count - 1, ((int)Math.Ceiling((_offset + height) / RowHeight) + 1) * Columns - 1);
        // WPF requires accessing InternalChildren before ItemContainerGenerator so the generator is initialized on the first measure pass.
        var children = InternalChildren;
        var generator = ItemContainerGenerator;
        if (generator == null) return viewport;
        _firstRealizedIndex = first;
        for (int child = children.Count - 1; child >= 0; child--)
        {
            var position = new GeneratorPosition(child, 0);
            int itemIndex = generator.IndexFromGeneratorPosition(position);
            if (itemIndex < first || itemIndex > last)
            {
                if (generator is IRecyclingItemContainerGenerator recycling) recycling.Recycle(position, 1); else generator.Remove(position, 1);
                RemoveInternalChildRange(child, 1);
            }
        }
        if (last >= first)
        {
            var position = generator.GeneratorPositionFromIndex(first);
            int childIndex = position.Offset == 0 ? position.Index : position.Index + 1;
            using (generator.StartAt(position, GeneratorDirection.Forward, true))
            {
                for (int index = first; index <= last; index++, childIndex++)
                {
                    var child = (UIElement)generator.GenerateNext(out bool realized);
                    if (realized || VisualTreeHelper.GetParent(child) != this)
                    {
                        if (childIndex >= InternalChildren.Count) AddInternalChild(child); else InsertInternalChild(childIndex, child);
                        generator.PrepareItemContainer(child);
                    }
                    child.Measure(new Size(width / Columns, RowHeight));
                }
            }
        }
        return viewport;
    }
    protected override Size ArrangeOverride(Size finalSize)
    {
        int index = _firstRealizedIndex;
        foreach (UIElement child in InternalChildren)
        {
            child.Arrange(new Rect(index % Columns * finalSize.Width / Columns, index / Columns * RowHeight - _offset, finalSize.Width / Columns, RowHeight));
            index++;
        }
        return finalSize;
    }
    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);
        ItemContainerGenerator.RemoveAll();
        if (InternalChildren.Count > 0) RemoveInternalChildRange(0, InternalChildren.Count);
        InvalidateMeasure();
    }
    protected override void BringIndexIntoView(int index)
    {
        double top = index / Columns * RowHeight;
        if (top < _offset) SetVerticalOffset(top);
        else if (top + RowHeight > _offset + _viewport.Height) SetVerticalOffset(top + RowHeight - _viewport.Height);
    }
    public Rect MakeVisible(Visual visual, Rect rectangle)
    {
        DependencyObject? item = visual;
        while (item != null && VisualTreeHelper.GetParent(item) != this) item = VisualTreeHelper.GetParent(item);
        if (item is UIElement child)
        {
            int index = ItemsControl.GetItemsOwner(this).ItemContainerGenerator.IndexFromContainer(child);
            if (index >= 0) { BringIndexIntoView(index); return new Rect(index % Columns * _viewport.Width / Columns, index / Columns * RowHeight - _offset, _viewport.Width / Columns, RowHeight); }
        }
        return rectangle;
    }
    public bool CanHorizontallyScroll { get; set; }
    public bool CanVerticallyScroll { get; set; } = true;
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => 0;
    public double VerticalOffset => _offset;
    public ScrollViewer ScrollOwner { get; set; } = null!;
    public void SetVerticalOffset(double offset)
    {
        if (double.IsNaN(offset)) offset = 0;
        double next = Math.Clamp(offset, 0, Math.Max(0, _extent.Height - _viewport.Height));
        if (next == _offset) return;
        _offset = next; InvalidateMeasure(); InvalidateArrange(); ScrollOwner?.InvalidateScrollInfo();
    }
    public void SetHorizontalOffset(double offset) { }
    public void LineUp() => SetVerticalOffset(_offset - RowHeight);
    public void LineDown() => SetVerticalOffset(_offset + RowHeight);
    public void MouseWheelUp() => SetVerticalOffset(_offset - RowHeight * Math.Max(1, SystemParameters.WheelScrollLines));
    public void MouseWheelDown() => SetVerticalOffset(_offset + RowHeight * Math.Max(1, SystemParameters.WheelScrollLines));
    public void PageUp() => SetVerticalOffset(_offset - _viewport.Height);
    public void PageDown() => SetVerticalOffset(_offset + _viewport.Height);
    public void LineLeft() { } public void LineRight() { }
    public void MouseWheelLeft() { } public void MouseWheelRight() { }
    public void PageLeft() { } public void PageRight() { }
}
