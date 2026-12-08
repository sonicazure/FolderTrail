using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace FolderTrail;

public static class BranchVisual
{
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached("IsActive", typeof(bool), typeof(BranchVisual), new FrameworkPropertyMetadata(false));
    public static bool GetIsActive(DependencyObject item) => (bool)item.GetValue(IsActiveProperty);
    public static void SetIsActive(DependencyObject item, bool value) => item.SetValue(IsActiveProperty, value);

    public static readonly DependencyProperty DirectionGlyphProperty = DependencyProperty.RegisterAttached("DirectionGlyph", typeof(string), typeof(BranchVisual), new FrameworkPropertyMetadata(""));
    public static string GetDirectionGlyph(DependencyObject item) => (string)item.GetValue(DirectionGlyphProperty);
    public static void SetDirectionGlyph(DependencyObject item, string value) => item.SetValue(DirectionGlyphProperty, value);

    public static readonly DependencyProperty IsDropTargetProperty = DependencyProperty.RegisterAttached("IsDropTarget", typeof(bool), typeof(BranchVisual), new FrameworkPropertyMetadata(false));
    public static bool GetIsDropTarget(DependencyObject item) => (bool)item.GetValue(IsDropTargetProperty);
    public static void SetIsDropTarget(DependencyObject item, bool value) => item.SetValue(IsDropTargetProperty, value);

    public static readonly DependencyProperty IsPinnedProperty = DependencyProperty.RegisterAttached("IsPinned", typeof(bool), typeof(BranchVisual), new FrameworkPropertyMetadata(false));
    public static bool GetIsPinned(DependencyObject item) => (bool)item.GetValue(IsPinnedProperty);
    public static void SetIsPinned(DependencyObject item, bool value) => item.SetValue(IsPinnedProperty, value);

    public static readonly DependencyProperty IsTopmostPinnedProperty = DependencyProperty.RegisterAttached("IsTopmostPinned", typeof(bool), typeof(BranchVisual), new FrameworkPropertyMetadata(false));
    public static bool GetIsTopmostPinned(DependencyObject item) => (bool)item.GetValue(IsTopmostPinnedProperty);
    public static void SetIsTopmostPinned(DependencyObject item, bool value) => item.SetValue(IsTopmostPinnedProperty, value);

    public static readonly DependencyProperty IsDimmedProperty = DependencyProperty.RegisterAttached("IsDimmed", typeof(bool), typeof(BranchVisual), new FrameworkPropertyMetadata(false));
    public static bool GetIsDimmed(DependencyObject item) => (bool)item.GetValue(IsDimmedProperty);
    public static void SetIsDimmed(DependencyObject item, bool value) => item.SetValue(IsDimmedProperty, value);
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

    private static Style? _headerButtonStyle;
    private static Style? _pillButtonStyle;
    private static Style? _listRowStyle;
    private static Style? _gridRowStyle;

    internal static void WarmUp()
    {
        _ = HeaderButton();
        _ = PillButton();
        _ = Row(false, 0, 4);
        _ = Row(true, 0, 4);
        _ = Scrollbar();
    }

    internal static Style HeaderButton()
    {
        if (_headerButtonStyle != null) return _headerButtonStyle;
        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 24d));
        style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 24d));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Muted));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));

        var template = new ControlTemplate(typeof(Button));
        var chrome = new FrameworkElementFactory(typeof(Border));
        chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        chrome.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        chrome.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
        chrome.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        chrome.AppendChild(presenter);
        template.VisualTree = chrome;
        style.Setters.Add(new Setter(Control.TemplateProperty, template));

        var pinned = new Trigger { Property = BranchVisual.IsPinnedProperty, Value = true };
        pinned.Setters.Add(new Setter(Control.BackgroundProperty, Palette.BranchSubtleFill));
        pinned.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Accent));
        style.Triggers.Add(pinned);

        var topmostPinned = new Trigger { Property = BranchVisual.IsTopmostPinnedProperty, Value = true };
        topmostPinned.Setters.Add(new Setter(Control.BackgroundProperty, Palette.BranchFill));
        topmostPinned.Setters.Add(new Setter(Control.BorderBrushProperty, Palette.Accent));
        topmostPinned.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Accent));
        style.Triggers.Add(topmostPinned);

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, Palette.HoverFill));
        hover.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Foreground));
        style.Triggers.Add(hover);

        var pinnedHover = new MultiTrigger();
        pinnedHover.Conditions.Add(new Condition(BranchVisual.IsPinnedProperty, true));
        pinnedHover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        pinnedHover.Setters.Add(new Setter(Control.BackgroundProperty, Palette.BranchFill));
        pinnedHover.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Accent));
        style.Triggers.Add(pinnedHover);

        var topmostHover = new MultiTrigger();
        topmostHover.Conditions.Add(new Condition(BranchVisual.IsTopmostPinnedProperty, true));
        topmostHover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        topmostHover.Setters.Add(new Setter(Control.BackgroundProperty, Palette.BranchFill));
        topmostHover.Setters.Add(new Setter(Control.BorderBrushProperty, Palette.Accent));
        topmostHover.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Accent));
        style.Triggers.Add(topmostHover);

        style.Seal();
        _headerButtonStyle = style;
        return style;
    }

    internal static Style PillButton()
    {
        if (_pillButtonStyle != null) return _pillButtonStyle;
        var style = new Style(typeof(Button));
        // Concentric geometry with the outer pill (height 24, padding 2, corner radius 12 -> inner 20, radius 10).
        // Deliberately borderless so pinned circular fill never clashes with the outer capsule border.
        style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 20d));
        style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 20d));
        style.Setters.Add(new Setter(FrameworkElement.CursorProperty, Cursors.Hand));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Muted));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));

        var template = new ControlTemplate(typeof(Button));
        var chrome = new FrameworkElementFactory(typeof(Border));
        chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(10));
        chrome.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        chrome.AppendChild(presenter);
        template.VisualTree = chrome;
        style.Setters.Add(new Setter(Control.TemplateProperty, template));

        var pinned = new Trigger { Property = BranchVisual.IsPinnedProperty, Value = true };
        pinned.Setters.Add(new Setter(Control.BackgroundProperty, Palette.BranchSubtleFill));
        pinned.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Accent));
        style.Triggers.Add(pinned);

        var topmostPinned = new Trigger { Property = BranchVisual.IsTopmostPinnedProperty, Value = true };
        topmostPinned.Setters.Add(new Setter(Control.BackgroundProperty, Palette.Accent));
        topmostPinned.Setters.Add(new Setter(Control.ForegroundProperty, Palette.AccentForeground));
        style.Triggers.Add(topmostPinned);

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, Palette.HoverFill));
        hover.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Foreground));
        style.Triggers.Add(hover);

        var pinnedHover = new MultiTrigger();
        pinnedHover.Conditions.Add(new Condition(BranchVisual.IsPinnedProperty, true));
        pinnedHover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        pinnedHover.Setters.Add(new Setter(Control.BackgroundProperty, Palette.BranchFill));
        pinnedHover.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Accent));
        style.Triggers.Add(pinnedHover);

        var topmostHover = new MultiTrigger();
        topmostHover.Conditions.Add(new Condition(BranchVisual.IsTopmostPinnedProperty, true));
        topmostHover.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, true));
        topmostHover.Setters.Add(new Setter(Control.BackgroundProperty, Palette.Accent));
        topmostHover.Setters.Add(new Setter(Control.ForegroundProperty, Palette.AccentForeground));
        style.Triggers.Add(topmostHover);

        style.Seal();
        _pillButtonStyle = style;
        return style;
    }

    internal static Style Row(bool grid, double width, int columns)
    {
        if (grid && _gridRowStyle != null) return _gridRowStyle;
        if (!grid && _listRowStyle != null) return _listRowStyle;
        var style = new Style(typeof(ListBoxItem));
        style.Setters.Add(new Setter(Control.PaddingProperty, grid ? new Thickness(4, 5, 4, 4) : new Thickness(9, 5, 9, 5)));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(3, 1.5, 3, 1.5)));
        style.Setters.Add(new Setter(Control.MinHeightProperty, 31d));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Palette.Foreground));
        style.Setters.Add(new Setter(System.Windows.Automation.AutomationProperties.NameProperty, new Binding(nameof(FileEntry.Name))));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        if (grid) style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 76d));

        var template = new ControlTemplate(typeof(ListBoxItem));
        var chrome = new FrameworkElementFactory(typeof(Border));
        chrome.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        chrome.SetBinding(Border.BackgroundProperty, new Binding("Background") { RelativeSource = RelativeSource.TemplatedParent });
        chrome.SetBinding(Border.BorderBrushProperty, new Binding("BorderBrush") { RelativeSource = RelativeSource.TemplatedParent });
        chrome.SetBinding(Border.BorderThicknessProperty, new Binding("BorderThickness") { RelativeSource = RelativeSource.TemplatedParent });

        var host = new FrameworkElementFactory(typeof(Grid));

        if (grid)
        {
            var bar = new FrameworkElementFactory(typeof(Border));
            bar.Name = "PART_BranchBar";
            bar.SetValue(Border.BackgroundProperty, Palette.Accent);
            bar.SetValue(Border.CornerRadiusProperty, new CornerRadius(1.5));
            bar.SetValue(UIElement.IsHitTestVisibleProperty, false);
            bar.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            bar.SetValue(FrameworkElement.WidthProperty, 18d);
            bar.SetValue(FrameworkElement.HeightProperty, 2.5);
            bar.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            bar.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
            bar.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1.5, 0, 0));
            host.AppendChild(bar);

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetBinding(FrameworkElement.MarginProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
            host.AppendChild(presenter);

            var arrow = new FrameworkElementFactory(typeof(TextBlock));
            arrow.Name = "PART_BranchArrow";
            arrow.SetBinding(TextBlock.TextProperty, new Binding { Path = new PropertyPath(BranchVisual.DirectionGlyphProperty), RelativeSource = RelativeSource.TemplatedParent });
            arrow.SetValue(TextBlock.ForegroundProperty, Palette.Accent);
            arrow.SetValue(UIElement.IsHitTestVisibleProperty, false);
            arrow.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);
            arrow.SetValue(TextBlock.FontSizeProperty, 9.5);
            arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Right);
            arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Top);
            arrow.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 1, 4, 0));
            host.AppendChild(arrow);
        }
        else
        {
            var colContent = new FrameworkElementFactory(typeof(ColumnDefinition));
            colContent.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
            var colCue = new FrameworkElementFactory(typeof(ColumnDefinition));
            colCue.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
            host.AppendChild(colContent);
            host.AppendChild(colCue);

            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(Grid.ColumnProperty, 0);
            presenter.SetBinding(FrameworkElement.MarginProperty, new Binding("Padding") { RelativeSource = RelativeSource.TemplatedParent });
            presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
            presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            host.AppendChild(presenter);

            // Quiet folder chevron in list view; directly hidden by ControlTemplate trigger when active branch expands (zero FindAncestor traversal).
            var chevron = new FrameworkElementFactory(typeof(TextBlock));
            chevron.Name = "PART_FolderChevron";
            chevron.SetValue(Grid.ColumnProperty, 1);
            chevron.SetValue(TextBlock.TextProperty, "›");
            chevron.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(FileEntry.FolderChevronVisibility)));
            chevron.SetValue(TextBlock.FontSizeProperty, 12d);
            chevron.SetValue(TextBlock.ForegroundProperty, Palette.Muted);
            chevron.SetValue(UIElement.OpacityProperty, 0.55);
            chevron.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            chevron.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 1));
            chevron.SetValue(UIElement.IsHitTestVisibleProperty, false);
            host.AppendChild(chevron);

            // Halo-inspired right-edge branch trail cue: direction glyph + soft accent dot.
            var cue = new FrameworkElementFactory(typeof(StackPanel));
            cue.Name = "PART_BranchCue";
            cue.SetValue(Grid.ColumnProperty, 1);
            cue.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
            cue.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            cue.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 9, 0));
            cue.SetValue(UIElement.IsHitTestVisibleProperty, false);
            cue.SetValue(UIElement.VisibilityProperty, Visibility.Collapsed);

            var arrow = new FrameworkElementFactory(typeof(TextBlock));
            arrow.Name = "PART_BranchArrow";
            arrow.SetBinding(TextBlock.TextProperty, new Binding { Path = new PropertyPath(BranchVisual.DirectionGlyphProperty), RelativeSource = RelativeSource.TemplatedParent });
            arrow.SetValue(TextBlock.ForegroundProperty, Palette.Accent);
            arrow.SetValue(TextBlock.FontSizeProperty, 11d);
            arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            arrow.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 5, 0));
            cue.AppendChild(arrow);

            var dot = new FrameworkElementFactory(typeof(Border));
            dot.Name = "PART_BranchDot";
            dot.SetValue(FrameworkElement.WidthProperty, 6d);
            dot.SetValue(FrameworkElement.HeightProperty, 6d);
            dot.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            dot.SetValue(Border.BackgroundProperty, Palette.Accent);
            dot.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            cue.AppendChild(dot);

            host.AppendChild(cue);
        }

        chrome.AppendChild(host);
        template.VisualTree = chrome;

        var activeVisual = new Trigger { Property = BranchVisual.IsActiveProperty, Value = true };
        if (grid)
        {
            activeVisual.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "PART_BranchBar"));
            activeVisual.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "PART_BranchArrow"));
        }
        else
        {
            activeVisual.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "PART_FolderChevron"));
            activeVisual.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Visible, "PART_BranchCue"));
        }
        template.Triggers.Add(activeVisual);

        style.Setters.Add(new Setter(Control.TemplateProperty, template));

        // Depth-of-field softening for inactive non-selected entries on parent layers.
        var dimmed = new MultiTrigger();
        dimmed.Conditions.Add(new Condition(BranchVisual.IsDimmedProperty, true));
        dimmed.Conditions.Add(new Condition(BranchVisual.IsActiveProperty, false));
        dimmed.Conditions.Add(new Condition(ListBoxItem.IsSelectedProperty, false));
        dimmed.Conditions.Add(new Condition(UIElement.IsMouseOverProperty, false));
        dimmed.Setters.Add(new Setter(UIElement.OpacityProperty, 0.72));
        style.Triggers.Add(dimmed);

        // Visual channel priority: Hover < ActiveBranch subtle tint < Selected blue fill+border < DropTarget highlight.
        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BackgroundProperty, Palette.HoverFill));
        style.Triggers.Add(hover);

        var branch = new Trigger { Property = BranchVisual.IsActiveProperty, Value = true };
        branch.Setters.Add(new Setter(Control.BackgroundProperty, Palette.BranchSubtleFill));
        branch.Setters.Add(new Setter(Control.BorderBrushProperty, Palette.ActiveBorder));
        branch.Setters.Add(new Setter(Control.FontWeightProperty, Typography.HeadingWeight));
        style.Triggers.Add(branch);

        var selected = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, Palette.SelectionFill));
        selected.Setters.Add(new Setter(Control.BorderBrushProperty, Palette.SelectionBorder));
        style.Triggers.Add(selected);

        var drop = new Trigger { Property = BranchVisual.IsDropTargetProperty, Value = true };
        drop.Setters.Add(new Setter(Control.BackgroundProperty, Palette.BranchFill));
        drop.Setters.Add(new Setter(Control.BorderBrushProperty, Palette.Accent));
        style.Triggers.Add(drop);

        style.Seal();
        if (grid) _gridRowStyle = style;
        else _listRowStyle = style;
        return style;
    }

    private static Style? _scrollbarStyle;
    private static ResourceDictionary? _contextMenuResources;

    internal static Style Scrollbar()
    {
        if (_scrollbarStyle != null) return _scrollbarStyle;
        var style = new Style(typeof(ScrollBar));
        style.Setters.Add(new Setter(FrameworkElement.WidthProperty, 8d));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 6, 2, 6)));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.ForegroundProperty, Palette.ScrollThumb));
        string markup = """
            <ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='{x:Type ScrollBar}'>
              <Grid Background='Transparent'>
                <Track x:Name='PART_Track' IsDirectionReversed='True' Orientation='Vertical'>
                  <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0' Focusable='False'/></Track.DecreaseRepeatButton>
                  <Track.Thumb>
                    <Thumb x:Name='PART_Thumb' MinHeight='24' Background='{Binding Foreground, RelativeSource={RelativeSource AncestorType={x:Type ScrollBar}}}' Opacity='0.44'>
                      <Thumb.Template>
                        <ControlTemplate TargetType='{x:Type Thumb}'>
                          <Border x:Name='Bar' Background='{TemplateBinding Background}' CornerRadius='2' Margin='2.2,2'/>
                        </ControlTemplate>
                      </Thumb.Template>
                    </Thumb>
                  </Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0' Focusable='False'/></Track.IncreaseRepeatButton>
                </Track>
              </Grid>
              <ControlTemplate.Triggers>
                <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='PART_Thumb' Property='Opacity' Value='0.9'/></Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
            """;
        var template = (ControlTemplate)XamlReader.Parse(markup);
        style.Setters.Add(new Setter(Control.TemplateProperty, template));
        style.Seal();
        _scrollbarStyle = style;
        return style;
    }

    internal static ContextMenu ApplyContextMenuTheme(ContextMenu menu)
    {
        menu.FontFamily = Typography.Ui;
        menu.FontSize = 12;
        Typography.Apply(menu);
        menu.Resources["FT.MenuBg"] = Palette.Background;
        menu.Resources["FT.MenuBorder"] = Palette.Border;
        menu.Resources["FT.MenuFg"] = Palette.Foreground;
        menu.Resources["FT.MenuMuted"] = Palette.Muted;
        menu.Resources["FT.MenuHover"] = Palette.HoverFill;
        menu.Resources["FT.MenuAccent"] = Palette.Accent;

        _contextMenuResources ??= (ResourceDictionary)XamlReader.Parse("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Style TargetType="ContextMenu">
                <Setter Property="SnapsToDevicePixels" Value="True"/>
                <Setter Property="HasDropShadow" Value="True"/>
                <Setter Property="Background" Value="{DynamicResource FT.MenuBg}"/>
                <Setter Property="BorderBrush" Value="{DynamicResource FT.MenuBorder}"/>
                <Setter Property="Foreground" Value="{DynamicResource FT.MenuFg}"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="ContextMenu">
                      <Border Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="1" CornerRadius="8" Padding="4" MinWidth="172">
                        <StackPanel IsItemsHost="True" KeyboardNavigation.DirectionalNavigation="Cycle"/>
                      </Border>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
              <Style TargetType="Separator">
                <Setter Property="Height" Value="1"/>
                <Setter Property="Margin" Value="8,4"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="Separator">
                      <Border Height="1" Background="{DynamicResource FT.MenuBorder}" Opacity="0.7"/>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
              <Style TargetType="MenuItem">
                <Setter Property="Foreground" Value="{DynamicResource FT.MenuFg}"/>
                <Setter Property="Background" Value="Transparent"/>
                <Setter Property="Padding" Value="10,6"/>
                <Setter Property="Cursor" Value="Hand"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="MenuItem">
                      <Grid>
                        <Border x:Name="Chrome" Background="{TemplateBinding Background}" CornerRadius="5" Padding="{TemplateBinding Padding}">
                          <Grid>
                            <Grid.ColumnDefinitions>
                              <ColumnDefinition Width="16"/>
                              <ColumnDefinition Width="*"/>
                              <ColumnDefinition Width="Auto"/>
                              <ColumnDefinition Width="14"/>
                            </Grid.ColumnDefinitions>
                            <TextBlock x:Name="CheckMark" Text="✓" FontSize="11" Foreground="{DynamicResource FT.MenuAccent}" VerticalAlignment="Center" HorizontalAlignment="Left" Visibility="Collapsed"/>
                            <ContentPresenter Grid.Column="1" ContentSource="Header" RecognizesAccessKey="True" VerticalAlignment="Center"/>
                            <TextBlock x:Name="Gesture" Grid.Column="2" Text="{TemplateBinding InputGestureText}" Foreground="{DynamicResource FT.MenuMuted}" FontSize="11" Margin="18,0,0,0" VerticalAlignment="Center"/>
                            <TextBlock x:Name="SubArrow" Grid.Column="3" Text="▸" Foreground="{DynamicResource FT.MenuMuted}" FontSize="10" HorizontalAlignment="Right" VerticalAlignment="Center" Visibility="Collapsed"/>
                          </Grid>
                        </Border>
                        <Popup x:Name="PART_Popup" Placement="Right" HorizontalOffset="2" IsOpen="{TemplateBinding IsSubmenuOpen}" AllowsTransparency="True" Focusable="False" PopupAnimation="Fade">
                          <Border Background="{DynamicResource FT.MenuBg}" BorderBrush="{DynamicResource FT.MenuBorder}" BorderThickness="1" CornerRadius="8" Padding="4" MinWidth="136">
                            <StackPanel IsItemsHost="True" KeyboardNavigation.DirectionalNavigation="Cycle"/>
                          </Border>
                        </Popup>
                      </Grid>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsChecked" Value="True"><Setter TargetName="CheckMark" Property="Visibility" Value="Visible"/></Trigger>
                        <Trigger Property="HasItems" Value="True"><Setter TargetName="SubArrow" Property="Visibility" Value="Visible"/></Trigger>
                        <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Chrome" Property="Background" Value="{DynamicResource FT.MenuHover}"/></Trigger>
                        <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.42"/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
            </ResourceDictionary>
            """);
        menu.Resources.MergedDictionaries.Add(_contextMenuResources);
        menu.Style = (Style)_contextMenuResources[typeof(ContextMenu)];
        return menu;
    }
}
