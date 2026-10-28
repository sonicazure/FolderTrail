using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace FolderTrail;

public static class BranchVisual
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached("IsActive", typeof(bool), typeof(BranchVisual), new FrameworkPropertyMetadata(false));
    public static bool GetIsActive(DependencyObject item) => (bool)item.GetValue(IsActiveProperty);
    public static void SetIsActive(DependencyObject item, bool value) => item.SetValue(IsActiveProperty, value);
    public static readonly DependencyProperty IsDropTargetProperty = DependencyProperty.RegisterAttached("IsDropTarget", typeof(bool), typeof(BranchVisual), new FrameworkPropertyMetadata(false));
    public static bool GetIsDropTarget(DependencyObject item) => (bool)item.GetValue(IsDropTargetProperty);
    public static void SetIsDropTarget(DependencyObject item, bool value) => item.SetValue(IsDropTargetProperty, value);
}

internal static class PanelStyles
{
    internal static Style Tooltip()
    {
        var style = new Style(typeof(ToolTip));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 360d));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Palette.Header));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Foreground));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Palette.Border));
        var template = new DataTemplate();
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new Binding("."));
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        text.SetValue(FrameworkElement.MaxWidthProperty, 330d);
        template.VisualTree = text;
        template.Seal();
        style.Setters.Add(new Setter(ContentControl.ContentTemplateProperty, template));
        return style;
    }
    internal static Style Row(bool grid, double width, int columns)
    {
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.PaddingProperty, grid ? new Thickness(4, 5, 4, 5) : new Thickness(9, 5, 9, 5)));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(3, 2, 3, 2)));
        style.Setters.Add(new Setter(Control.MinHeightProperty, 30d));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Foreground));
        style.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty, new Binding(nameof(FileEntry.Name))));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        if (grid) style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 66d));
        var template = new ControlTemplate(typeof(ListBoxItem));
        var chrome = new FrameworkElementFactory(typeof(Border));
        chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        chrome.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        chrome.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
        chrome.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
        chrome.SetBinding(Border.PaddingProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        chrome.AppendChild(presenter); template.VisualTree = chrome;
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, Palette.HoverFill)); style.Triggers.Add(hover);
        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, Palette.SelectionFill));
        selected.Setters.Add(new Setter(Control.BorderBrushProperty, Palette.SelectionFill)); style.Triggers.Add(selected);
        var branch = new Trigger { Property = BranchVisual.IsActiveProperty, Value = true };
        branch.Setters.Add(new Setter(Control.BackgroundProperty, Palette.BranchFill));
        branch.Setters.Add(new Setter(Control.BorderBrushProperty, Palette.Accent)); style.Triggers.Add(branch);
        var drop = new Trigger { Property = BranchVisual.IsDropTargetProperty, Value = true };
        drop.Setters.Add(new Setter(Control.BackgroundProperty, Palette.BranchFill));
        drop.Setters.Add(new Setter(Control.BorderBrushProperty, Palette.Accent)); style.Triggers.Add(drop);
        return style;
    }

    internal static Style Scrollbar()
    {
        var style = new Style(typeof(ScrollBar));
        style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 10d));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        // Track's Thumb property is not an ordinary visual child, so use a small XAML template.
        style.Setters.Add(new Setter(Control.ForegroundProperty, Palette.ScrollThumb));
        string markup = "<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ScrollBar}'><Grid Background='Transparent'><Track x:Name='PART_Track' IsDirectionReversed='True' Orientation='Vertical'><Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'/></Track.DecreaseRepeatButton><Track.Thumb><Thumb MinHeight='20' Background='{Binding Foreground, RelativeSource={RelativeSource AncestorType={x:Type ScrollBar}}}'><Thumb.Template><ControlTemplate TargetType='{x:Type Thumb}'><Border Background='{TemplateBinding Background}' CornerRadius='3' Margin='3,2'/></ControlTemplate></Thumb.Template></Thumb></Track.Thumb><Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'/></Track.IncreaseRepeatButton></Track></Grid></ControlTemplate>";
        var template = (ControlTemplate)System.Windows.Markup.XamlReader.Parse(markup);
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        return style;
    }
}
