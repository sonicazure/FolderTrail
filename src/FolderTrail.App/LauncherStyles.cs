using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;

namespace FolderTrail;

internal static class LauncherStyles
{
    internal static void Apply(FrameworkElement target)
    {
        target.Resources["FT.Surface"] = Palette.Background;
        target.Resources["FT.Header"] = Palette.Header;
        target.Resources["FT.Control"] = Palette.ControlFill;
        target.Resources["FT.Text"] = Palette.Foreground;
        target.Resources["FT.Muted"] = Palette.Muted;
        target.Resources["FT.Border"] = Palette.Border;
        target.Resources["FT.Accent"] = Palette.Accent;
        target.Resources["FT.AccentFg"] = Palette.AccentForeground;
        target.Resources["FT.Hover"] = Palette.HoverFill;
        target.Resources["FT.Branch"] = Palette.BranchFill;
        target.Resources["FT.Selection"] = Palette.SelectionFill;
        target.Resources.Add(typeof(ScrollBar), PanelStyles.Scrollbar());
        target.Resources.Add(typeof(ToolTip), PanelStyles.Tooltip());
        target.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse("""
            <ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Style TargetType="Button">
                <Setter Property="Background" Value="{DynamicResource FT.Control}"/>
                <Setter Property="Foreground" Value="{DynamicResource FT.Text}"/>
                <Setter Property="BorderBrush" Value="{DynamicResource FT.Border}"/>
                <Setter Property="BorderThickness" Value="1"/>
                <Setter Property="Padding" Value="14,7"/>
                <Setter Property="MinHeight" Value="34"/>
                <Setter Property="FontSize" Value="12.5"/>
                <Setter Property="Cursor" Value="Hand"/>
                <Setter Property="HorizontalContentAlignment" Value="Center"/>
                <Setter Property="VerticalContentAlignment" Value="Center"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="Button">
                      <Border x:Name="Chrome" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}" CornerRadius="7" Padding="{TemplateBinding Padding}">
                        <ContentPresenter RecognizesAccessKey="True" HorizontalAlignment="{TemplateBinding HorizontalContentAlignment}" VerticalAlignment="{TemplateBinding VerticalContentAlignment}"/>
                      </Border>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Chrome" Property="Background" Value="{DynamicResource FT.Hover}"/></Trigger>
                        <Trigger Property="IsPressed" Value="True"><Setter TargetName="Chrome" Property="Opacity" Value="0.75"/></Trigger>
                        <Trigger Property="IsKeyboardFocused" Value="True"><Setter TargetName="Chrome" Property="BorderBrush" Value="{DynamicResource FT.Accent}"/></Trigger>
                        <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Chrome" Property="Opacity" Value="0.42"/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
              <Style x:Key="FT.PrimaryButton" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
                <Setter Property="Background" Value="{DynamicResource FT.Accent}"/>
                <Setter Property="BorderBrush" Value="{DynamicResource FT.Accent}"/>
                <Setter Property="Foreground" Value="{DynamicResource FT.AccentFg}"/>
              </Style>
              <Style x:Key="FT.NavTab" TargetType="RadioButton">
                <Setter Property="Foreground" Value="{DynamicResource FT.Muted}"/>
                <Setter Property="Background" Value="Transparent"/>
                <Setter Property="FontSize" Value="13"/>
                <Setter Property="Padding" Value="16,7"/>
                <Setter Property="Cursor" Value="Hand"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="RadioButton">
                      <Border x:Name="Chrome" Background="{TemplateBinding Background}" CornerRadius="7" Padding="{TemplateBinding Padding}">
                        <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"/>
                      </Border>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Chrome" Property="Background" Value="{DynamicResource FT.Hover}"/><Setter Property="Foreground" Value="{DynamicResource FT.Text}"/></Trigger>
                        <Trigger Property="IsChecked" Value="True"><Setter TargetName="Chrome" Property="Background" Value="{DynamicResource FT.Surface}"/><Setter Property="Foreground" Value="{DynamicResource FT.Text}"/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
              <Style TargetType="TextBox">
                <Setter Property="Background" Value="{DynamicResource FT.Control}"/>
                <Setter Property="Foreground" Value="{DynamicResource FT.Text}"/>
                <Setter Property="CaretBrush" Value="{DynamicResource FT.Text}"/>
                <Setter Property="BorderBrush" Value="{DynamicResource FT.Border}"/>
                <Setter Property="BorderThickness" Value="1"/>
                <Setter Property="SelectionBrush" Value="{DynamicResource FT.Selection}"/>
                <Setter Property="Padding" Value="10,6"/>
                <Setter Property="MinHeight" Value="34"/>
                <Setter Property="FontSize" Value="12.5"/>
                <Setter Property="VerticalContentAlignment" Value="Center"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="TextBox">
                      <Border x:Name="Chrome" CornerRadius="6" Background="{TemplateBinding Background}" BorderBrush="{TemplateBinding BorderBrush}" BorderThickness="{TemplateBinding BorderThickness}">
                        <ScrollViewer x:Name="PART_ContentHost" Margin="{TemplateBinding Padding}"/>
                      </Border>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsKeyboardFocusWithin" Value="True"><Setter TargetName="Chrome" Property="BorderBrush" Value="{DynamicResource FT.Accent}"/></Trigger>
                        <Trigger Property="IsEnabled" Value="False"><Setter TargetName="Chrome" Property="Opacity" Value="0.42"/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
              <Style TargetType="ComboBoxItem">
                <Setter Property="Foreground" Value="{DynamicResource FT.Text}"/>
                <Setter Property="Background" Value="Transparent"/>
                <Setter Property="Padding" Value="10,7"/>
                <Setter Property="Cursor" Value="Hand"/>
                <Setter Property="HorizontalContentAlignment" Value="Stretch"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="ComboBoxItem">
                      <Border x:Name="Chrome" Background="{TemplateBinding Background}" CornerRadius="5" Padding="{TemplateBinding Padding}"><ContentPresenter/></Border>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsHighlighted" Value="True"><Setter TargetName="Chrome" Property="Background" Value="{DynamicResource FT.Hover}"/></Trigger>
                        <Trigger Property="IsSelected" Value="True"><Setter TargetName="Chrome" Property="Background" Value="{DynamicResource FT.Branch}"/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
              <Style TargetType="ComboBox">
                <Setter Property="Foreground" Value="{DynamicResource FT.Text}"/>
                <Setter Property="MinHeight" Value="34"/>
                <Setter Property="FontSize" Value="12.5"/>
                <Setter Property="Cursor" Value="Hand"/>
                <Setter Property="ScrollViewer.HorizontalScrollBarVisibility" Value="Disabled"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="ComboBox">
                      <Grid>
                        <ToggleButton x:Name="DropToggle" Focusable="False" ClickMode="Press" Cursor="Hand" IsChecked="{Binding IsDropDownOpen, RelativeSource={RelativeSource TemplatedParent}, Mode=TwoWay}">
                          <ToggleButton.Template><ControlTemplate TargetType="ToggleButton"><Border x:Name="Chrome" CornerRadius="6" Background="{DynamicResource FT.Control}" BorderBrush="{DynamicResource FT.Border}" BorderThickness="1"/><ControlTemplate.Triggers><Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Chrome" Property="Background" Value="{DynamicResource FT.Hover}"/></Trigger><Trigger Property="IsChecked" Value="True"><Setter TargetName="Chrome" Property="BorderBrush" Value="{DynamicResource FT.Accent}"/></Trigger></ControlTemplate.Triggers></ControlTemplate></ToggleButton.Template>
                        </ToggleButton>
                        <ContentPresenter Margin="11,5,28,5" VerticalAlignment="Center" IsHitTestVisible="False" Content="{TemplateBinding SelectionBoxItem}" ContentTemplate="{TemplateBinding SelectionBoxItemTemplate}"/>
                        <Path Data="M0,0 L4,4 L8,0" Stroke="{DynamicResource FT.Muted}" StrokeThickness="1.35" HorizontalAlignment="Right" VerticalAlignment="Center" Margin="0,0,11,0" IsHitTestVisible="False"/>
                        <Border x:Name="FocusBorder" CornerRadius="6" BorderBrush="Transparent" BorderThickness="1" IsHitTestVisible="False"/>
                        <Popup x:Name="PART_Popup" Placement="Bottom" IsOpen="{TemplateBinding IsDropDownOpen}" AllowsTransparency="True" Focusable="False" PopupAnimation="Fade">
                          <Border MinWidth="{TemplateBinding ActualWidth}" MaxHeight="260" Background="{DynamicResource FT.Surface}" BorderBrush="{DynamicResource FT.Border}" BorderThickness="1" CornerRadius="8" Margin="0,4,0,0" Padding="4">
                            <ScrollViewer CanContentScroll="True"><ItemsPresenter KeyboardNavigation.DirectionalNavigation="Contained"/></ScrollViewer>
                          </Border>
                        </Popup>
                      </Grid>
                      <ControlTemplate.Triggers><Trigger Property="IsKeyboardFocusWithin" Value="True"><Setter TargetName="FocusBorder" Property="BorderBrush" Value="{DynamicResource FT.Accent}"/></Trigger><Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.42"/></Trigger></ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
              <Style TargetType="CheckBox">
                <Setter Property="Foreground" Value="{DynamicResource FT.Text}"/>
                <Setter Property="MinHeight" Value="28"/>
                <Setter Property="FontSize" Value="12.5"/>
                <Setter Property="Cursor" Value="Hand"/>
                <Setter Property="VerticalContentAlignment" Value="Center"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="CheckBox">
                      <Grid Background="Transparent" VerticalAlignment="Center">
                        <Grid.ColumnDefinitions><ColumnDefinition Width="Auto"/><ColumnDefinition Width="*"/></Grid.ColumnDefinitions>
                        <Border x:Name="Track" Width="38" Height="22" CornerRadius="11" Background="{DynamicResource FT.Control}" BorderBrush="{DynamicResource FT.Border}" BorderThickness="1" VerticalAlignment="Center">
                          <Border x:Name="Knob" Width="16" Height="16" CornerRadius="8" Background="{DynamicResource FT.Muted}" HorizontalAlignment="Left" VerticalAlignment="Center" Margin="2,0,0,0"/>
                        </Border>
                        <ContentPresenter Grid.Column="1" Margin="8,0,0,0" RecognizesAccessKey="True" VerticalAlignment="Center"/>
                      </Grid>
                      <ControlTemplate.Triggers>
                        <Trigger Property="IsChecked" Value="True">
                          <Setter TargetName="Track" Property="Background" Value="{DynamicResource FT.Accent}"/>
                          <Setter TargetName="Track" Property="BorderBrush" Value="{DynamicResource FT.Accent}"/>
                          <Setter TargetName="Knob" Property="Background" Value="{DynamicResource FT.AccentFg}"/>
                          <Setter TargetName="Knob" Property="HorizontalAlignment" Value="Right"/>
                          <Setter TargetName="Knob" Property="Margin" Value="0,0,2,0"/>
                        </Trigger>
                        <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Track" Property="Opacity" Value="0.9"/></Trigger>
                        <Trigger Property="IsEnabled" Value="False"><Setter Property="Opacity" Value="0.42"/></Trigger>
                      </ControlTemplate.Triggers>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
              <Style TargetType="Slider">
                <Setter Property="Cursor" Value="Hand"/>
                <Setter Property="VerticalAlignment" Value="Center"/>
                <Setter Property="IsMoveToPointEnabled" Value="True"/>
                <Setter Property="Template">
                  <Setter.Value>
                    <ControlTemplate TargetType="Slider">
                      <Grid VerticalAlignment="Center" Height="22">
                        <Border Height="4" CornerRadius="2" Background="{DynamicResource FT.Border}" VerticalAlignment="Center"/>
                        <Track x:Name="PART_Track">
                          <Track.DecreaseRepeatButton>
                            <RepeatButton Command="Slider.DecreaseLarge" Focusable="False">
                              <RepeatButton.Template>
                                <ControlTemplate TargetType="RepeatButton">
                                  <Border Height="4" CornerRadius="2" Background="{DynamicResource FT.Accent}" VerticalAlignment="Center"/>
                                </ControlTemplate>
                              </RepeatButton.Template>
                            </RepeatButton>
                          </Track.DecreaseRepeatButton>
                          <Track.IncreaseRepeatButton>
                            <RepeatButton Command="Slider.IncreaseLarge" Opacity="0" Focusable="False"/>
                          </Track.IncreaseRepeatButton>
                          <Track.Thumb>
                            <Thumb Width="16" Height="16" Cursor="Hand">
                              <Thumb.Template>
                                <ControlTemplate TargetType="Thumb">
                                  <Border x:Name="Dot" Width="16" Height="16" CornerRadius="8" Background="{DynamicResource FT.Surface}" BorderBrush="{DynamicResource FT.Accent}" BorderThickness="2"/>
                                  <ControlTemplate.Triggers>
                                    <Trigger Property="IsMouseOver" Value="True"><Setter TargetName="Dot" Property="Background" Value="{DynamicResource FT.Branch}"/></Trigger>
                                  </ControlTemplate.Triggers>
                                </ControlTemplate>
                              </Thumb.Template>
                            </Thumb>
                          </Track.Thumb>
                        </Track>
                      </Grid>
                    </ControlTemplate>
                  </Setter.Value>
                </Setter>
              </Style>
            </ResourceDictionary>
            """));
    }
}
