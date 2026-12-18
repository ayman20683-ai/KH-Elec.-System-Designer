using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using KH.Revit.Util;
using Newtonsoft.Json.Linq;

namespace KH.Revit.Ui
{
    /// <summary>
    /// The KH BIM Tools look (as in KH Batch Export Manager and KH Clash Manager): "KH" in the accent colour and the
    /// tool name in the header, outlined and filled accent buttons, blue selected tabs, upper-case card titles, stat
    /// cards, and a Light / Dark switch. Each tool keeps its own choice. Brushes are dynamic resources on the window,
    /// so switching the theme repaints the open window.
    /// </summary>
    public static class KhTheme
    {
        public const string Bg = "KH.Bg", Panel = "KH.Panel", Line = "KH.Border", Input = "KH.Input", Text = "KH.Text",
            Muted = "KH.Muted", Accent = "KH.Accent", OnAccent = "KH.OnAccent", Sel = "KH.Sel", Red = "KH.Red",
            Amber = "KH.Amber", Green = "KH.Green", Purple = "KH.Purple", Hover = "KH.Hover";

        /// <summary>Why the control styles could not be loaded (null when they were).</summary>
        public static string StyleError;

        static readonly Dictionary<string, (string Light, string Dark)> Palette = new Dictionary<string, (string, string)>
        {
            [Bg] = ("#F3F5F8", "#1C2128"),
            [Panel] = ("#FFFFFF", "#22272E"),
            [Line] = ("#D0D7DE", "#373E47"),
            [Input] = ("#EEF1F5", "#2A3038"),
            [Text] = ("#1F2328", "#ADBAC7"),
            [Muted] = ("#656D76", "#768390"),
            [Accent] = ("#0969DA", "#3D8BD9"),
            [OnAccent] = ("#FFFFFF", "#FFFFFF"),
            [Sel] = ("#DDF4FF", "#1D3048"),
            [Red] = ("#CF222E", "#E5534B"),
            [Amber] = ("#9A6700", "#C69026"),
            [Green] = ("#1A7F37", "#57AB5A"),
            [Purple] = ("#8250DF", "#986EE2"),
            [Hover] = ("#E6EAEF", "#323942"),
        };

        // ------------------------------------------------------------ theme

        /// <summary>Styles, palette (the tool's saved choice), font and colours on the window.</summary>
        public static void Apply(Window w, string tool)
        {
            // the control styles; should Revit's WPF refuse them, the window still opens with the standard controls
            try { w.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Styles)); }
            catch (Exception ex) { StyleError = ex.Message; }
            SetPalette(w, IsDark(tool));
            w.SetResourceReference(Control.BackgroundProperty, Bg);
            w.SetResourceReference(Control.ForegroundProperty, Text);
            w.FontFamily = new FontFamily("Segoe UI");
            w.FontSize = 13;
        }

        public static void SetPalette(FrameworkElement w, bool dark)
        {
            foreach (var kv in Palette)
            {
                var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? kv.Value.Dark : kv.Value.Light));
                b.Freeze();
                w.Resources[kv.Key] = b;
            }
        }

        static string File => Path.Combine(Paths.Root, "ui-theme.json");

        public static bool IsDark(string tool)
        {
            try { return System.IO.File.Exists(File) && (string)JObject.Parse(System.IO.File.ReadAllText(File))[tool] == "dark"; }
            catch (Exception) { return false; }
        }

        static void Save(string tool, bool dark)
        {
            try
            {
                var j = System.IO.File.Exists(File) ? JObject.Parse(System.IO.File.ReadAllText(File)) : new JObject();
                j[tool] = dark ? "dark" : "light";
                System.IO.File.WriteAllText(File, j.ToString());
            }
            catch (Exception) { /* the choice is only not remembered */ }
        }

        // ------------------------------------------------------------ building blocks

        /// <summary>"KH Tool name | model  [badge]   ... ? Help  Light | Dark".</summary>
        public static UIElement Header(Window w, string tool, string name, string model, string badge, Action help)
        {
            var bar = new DockPanel { Margin = new Thickness(0) };
            var host = new Border { Padding = new Thickness(16, 12, 16, 12), BorderThickness = new Thickness(0, 0, 0, 1), Child = bar };
            host.SetResourceReference(Control.BackgroundProperty, Panel);
            host.SetResourceReference(Border.BorderBrushProperty, Line);

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(right, Dock.Right);
            if (help != null)
            {
                var h = Btn("?  Help", "KH.Outline");
                h.Margin = new Thickness(0, 0, 10, 0);
                h.Click += (s, e) => help();
                right.Children.Add(h);
            }
            var light = new ToggleButton { Content = "Light", Style = w.TryFindResource("KH.Segment") as Style };
            var dark = new ToggleButton { Content = "Dark", Style = w.TryFindResource("KH.Segment") as Style };
            var isDark = IsDark(tool);
            light.IsChecked = !isDark;
            dark.IsChecked = isDark;
            void Pick(bool d)
            {
                light.IsChecked = !d;
                dark.IsChecked = d;
                SetPalette(w, d);
                Save(tool, d);
            }
            light.Click += (s, e) => Pick(false);
            dark.Click += (s, e) => Pick(true);
            right.Children.Add(light);
            right.Children.Add(dark);
            bar.Children.Add(right);

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock { FontSize = 20, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            var kh = new System.Windows.Documents.Run("KH ");
            kh.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, Accent);
            title.Inlines.Add(kh);
            title.Inlines.Add(new System.Windows.Documents.Run(name));
            left.Children.Add(title);
            if (!string.IsNullOrEmpty(model))
            {
                var sep = new Border { Width = 1, Height = 18, Margin = new Thickness(12, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
                sep.SetResourceReference(Border.BackgroundProperty, Line);
                left.Children.Add(sep);
                left.Children.Add(MutedText(model, 14));
            }
            if (!string.IsNullOrEmpty(badge)) left.Children.Add(Badge(badge, Accent));
            bar.Children.Add(left);
            return host;
        }

        public static Border Badge(string text, string brush)
        {
            var t = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold };
            t.SetResourceReference(TextBlock.ForegroundProperty, brush);
            var b = new Border
            {
                Child = t, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(7, 1, 7, 2),
                Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            };
            b.SetResourceReference(Border.BorderBrushProperty, brush);
            return b;
        }

        /// <summary>A card: upper-case title and its content.</summary>
        public static Border Card(string title, UIElement content, Thickness? margin = null)
        {
            var panel = new DockPanel();
            if (!string.IsNullOrEmpty(title))
            {
                var t = SectionTitle(title);
                DockPanel.SetDock(t, Dock.Top);
                panel.Children.Add(t);
            }
            panel.Children.Add(content);
            return Box(panel, new Thickness(12, 10, 12, 12), margin ?? new Thickness(0, 0, 0, 10));
        }

        public static Border Box(UIElement child, Thickness padding, Thickness margin)
        {
            var b = new Border { Child = child, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = padding, Margin = margin };
            b.SetResourceReference(Border.BackgroundProperty, Panel);
            b.SetResourceReference(Border.BorderBrushProperty, Line);
            return b;
        }

        public static TextBlock SectionTitle(string text) =>
            new TextBlock { Text = text.ToUpperInvariant(), FontSize = 11.5, FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 8) };

        public static TextBlock MutedText(string text, double size = 12)
        {
            var t = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            t.SetResourceReference(TextBlock.ForegroundProperty, Muted);
            return t;
        }

        /// <summary>A stat card (label above a big number in a palette colour); returns the number's TextBlock.</summary>
        public static Border Stat(string label, string brush, out TextBlock value)
        {
            var panel = new StackPanel();
            panel.Children.Add(MutedText(label));
            value = new TextBlock { Text = "–", FontSize = 22, FontWeight = FontWeights.Bold };
            value.SetResourceReference(TextBlock.ForegroundProperty, brush);
            panel.Children.Add(value);
            return Box(panel, new Thickness(10, 6, 10, 6), new Thickness(0, 0, 8, 0));
        }

        /// <summary>A button in one of the KH styles: null (plain), KH.Primary or KH.Outline.</summary>
        public static Button Btn(string text, string style = null)
        {
            var b = new Button { Content = text };
            if (style != null) b.SetResourceReference(FrameworkElement.StyleProperty, style);
            return b;
        }

        // ------------------------------------------------------------ control styles

        const string Styles = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>

  <Style TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
    <Setter Property='Background' Value='{DynamicResource KH.Input}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource KH.Border}'/>
    <Setter Property='Padding' Value='12,5'/>
    <Setter Property='Margin' Value='0,0,6,0'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='1' CornerRadius='4' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource KH.Accent}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter TargetName='b' Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='KH.Primary' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Background' Value='{DynamicResource KH.Accent}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource KH.Accent}'/>
    <Setter Property='Foreground' Value='{DynamicResource KH.OnAccent}'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
  </Style>
  <Style x:Key='KH.Outline' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderBrush' Value='{DynamicResource KH.Accent}'/>
    <Setter Property='Foreground' Value='{DynamicResource KH.Accent}'/>
  </Style>

  <Style x:Key='KH.Segment' TargetType='ToggleButton'>
    <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
    <Setter Property='Background' Value='{DynamicResource KH.Input}'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ToggleButton'>
          <Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{DynamicResource KH.Border}' BorderThickness='1' Padding='12,5'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='b' Property='Background' Value='{DynamicResource KH.Accent}'/>
              <Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource KH.Accent}'/>
              <Setter Property='Foreground' Value='{DynamicResource KH.OnAccent}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style x:Key='KH.Chip' TargetType='ToggleButton'>
    <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
    <Setter Property='Margin' Value='0,0,8,0'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ToggleButton'>
          <Border x:Name='b' Background='{DynamicResource KH.Input}' BorderBrush='{DynamicResource KH.Border}' BorderThickness='1'
                  CornerRadius='4' Padding='12,6'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='b' Property='Background' Value='{DynamicResource KH.Sel}'/>
              <Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource KH.Accent}'/>
              <Setter Property='Foreground' Value='{DynamicResource KH.Accent}'/>
              <Setter Property='FontWeight' Value='SemiBold'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='TextBox'>
    <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
    <Setter Property='Background' Value='{DynamicResource KH.Input}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource KH.Border}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource KH.Text}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='6,3'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='b' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='3'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource KH.Accent}'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter TargetName='b' Property='Opacity' Value='0.5'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <ControlTemplate x:Key='KH.ComboToggle' TargetType='ToggleButton'>
    <Border x:Name='b' Background='{DynamicResource KH.Input}' BorderBrush='{DynamicResource KH.Border}' BorderThickness='1' CornerRadius='3'>
      <Path HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,8,0' Data='M0,0 L4,4 L8,0'
            Stroke='{DynamicResource KH.Muted}' StrokeThickness='1.5'/>
    </Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource KH.Accent}'/></Trigger>
    </ControlTemplate.Triggers>
  </ControlTemplate>
  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
    <Setter Property='MinHeight' Value='26'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid>
            <ToggleButton Template='{StaticResource KH.ComboToggle}' Focusable='False' ClickMode='Press'
                          IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'/>
            <ContentPresenter x:Name='content' IsHitTestVisible='False' Margin='8,3,24,3' VerticalAlignment='Center'
                              Content='{TemplateBinding SelectionBoxItem}' ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'/>
            <TextBox x:Name='PART_EditableTextBox' Visibility='Hidden' Margin='1,1,22,1' Background='Transparent' BorderThickness='0'
                     IsReadOnly='{TemplateBinding IsReadOnly}'/>
            <Popup x:Name='PART_Popup' IsOpen='{TemplateBinding IsDropDownOpen}' Placement='Bottom' AllowsTransparency='True' Focusable='False'>
              <Border Background='{DynamicResource KH.Panel}' BorderBrush='{DynamicResource KH.Border}' BorderThickness='1'
                      MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}' MaxHeight='{TemplateBinding MaxDropDownHeight}'>
                <ScrollViewer><ItemsPresenter KeyboardNavigation.DirectionalNavigation='Contained'/></ScrollViewer>
              </Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsEditable' Value='True'>
              <Setter TargetName='PART_EditableTextBox' Property='Visibility' Value='Visible'/>
              <Setter TargetName='content' Property='Visibility' Value='Hidden'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.5'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBoxItem'>
          <Border x:Name='b' Padding='8,4' Background='Transparent'><ContentPresenter/></Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='b' Property='Background' Value='{DynamicResource KH.Sel}'/></Trigger>
            <Trigger Property='IsSelected' Value='True'><Setter Property='Foreground' Value='{DynamicResource KH.Accent}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='CheckBox'>
    <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
    <Setter Property='Margin' Value='0,3,0,3'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='CheckBox'>
          <StackPanel Orientation='Horizontal' Background='Transparent'>
            <Border x:Name='box' Width='15' Height='15' CornerRadius='3' BorderThickness='1' VerticalAlignment='Center'
                    Background='{DynamicResource KH.Input}' BorderBrush='{DynamicResource KH.Border}'>
              <Path x:Name='tick' Data='M2,7 L6,11 L12,3' Stroke='White' StrokeThickness='2' Visibility='Collapsed'/>
            </Border>
            <ContentPresenter Margin='8,0,0,0' VerticalAlignment='Center'/>
          </StackPanel>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='box' Property='Background' Value='{DynamicResource KH.Accent}'/>
              <Setter TargetName='box' Property='BorderBrush' Value='{DynamicResource KH.Accent}'/>
              <Setter TargetName='tick' Property='Visibility' Value='Visible'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='RadioButton'>
    <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
    <Setter Property='Margin' Value='0,3,16,3'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RadioButton'>
          <StackPanel Orientation='Horizontal' Background='Transparent'>
            <Grid Width='15' Height='15' VerticalAlignment='Center'>
              <Ellipse x:Name='ring' Fill='{DynamicResource KH.Input}' Stroke='{DynamicResource KH.Border}'/>
              <Ellipse x:Name='dot' Width='7' Height='7' Fill='{DynamicResource KH.Accent}' Visibility='Collapsed'/>
            </Grid>
            <ContentPresenter Margin='8,0,0,0' VerticalAlignment='Center'/>
          </StackPanel>
          <ControlTemplate.Triggers>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='dot' Property='Visibility' Value='Visible'/>
              <Setter TargetName='ring' Property='Stroke' Value='{DynamicResource KH.Accent}'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter Property='Opacity' Value='0.45'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='TabControl'>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TabControl'>
          <DockPanel>
            <TabPanel DockPanel.Dock='Top' IsItemsHost='True' Margin='0,0,0,10'/>
            <ContentPresenter ContentSource='SelectedContent'/>
          </DockPanel>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
  <Style TargetType='TabItem'>
    <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TabItem'>
          <Border x:Name='b' Background='{DynamicResource KH.Input}' BorderBrush='{DynamicResource KH.Border}' BorderThickness='1'
                  Padding='18,6' Margin='0,0,-1,0' Cursor='Hand'>
            <ContentPresenter ContentSource='Header' HorizontalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsSelected' Value='True'>
              <Setter TargetName='b' Property='Background' Value='{DynamicResource KH.Accent}'/>
              <Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource KH.Accent}'/>
              <Setter Property='Foreground' Value='{DynamicResource KH.OnAccent}'/>
            </Trigger>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='b' Property='BorderBrush' Value='{DynamicResource KH.Accent}'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='Expander'>
    <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
    <Setter Property='Margin' Value='0,0,0,6'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Expander'>
          <Border BorderBrush='{DynamicResource KH.Border}' BorderThickness='1' CornerRadius='4'>
            <DockPanel>
              <ToggleButton DockPanel.Dock='Top' Cursor='Hand' IsChecked='{Binding IsExpanded, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
                <ToggleButton.Template>
                  <ControlTemplate TargetType='ToggleButton'>
                    <Border x:Name='h' Background='{DynamicResource KH.Input}' Padding='10,6'>
                      <StackPanel Orientation='Horizontal'>
                        <Path x:Name='arrow' Data='M0,0 L4,4 L0,8' Stroke='{DynamicResource KH.Muted}' StrokeThickness='1.5'
                              VerticalAlignment='Center' Margin='0,0,10,0'/>
                        <ContentPresenter TextElement.FontWeight='SemiBold'/>
                      </StackPanel>
                    </Border>
                    <ControlTemplate.Triggers>
                      <Trigger Property='IsChecked' Value='True'><Setter TargetName='arrow' Property='Data' Value='M0,0 L4,4 L8,0'/></Trigger>
                      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='h' Property='Background' Value='{DynamicResource KH.Hover}'/></Trigger>
                    </ControlTemplate.Triggers>
                  </ControlTemplate>
                </ToggleButton.Template>
                <ContentPresenter Content='{TemplateBinding Header}'/>
              </ToggleButton>
              <ContentPresenter x:Name='body' Margin='10,6,10,8' Visibility='Collapsed'/>
            </DockPanel>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsExpanded' Value='True'><Setter TargetName='body' Property='Visibility' Value='Visible'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='DataGrid'>
    <Setter Property='Background' Value='{DynamicResource KH.Panel}'/>
    <Setter Property='RowBackground' Value='{DynamicResource KH.Panel}'/>
    <Setter Property='AlternatingRowBackground' Value='{DynamicResource KH.Panel}'/>
    <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource KH.Border}'/>
    <Setter Property='HorizontalGridLinesBrush' Value='{DynamicResource KH.Border}'/>
    <Setter Property='VerticalGridLinesBrush' Value='{DynamicResource KH.Border}'/>
    <Setter Property='GridLinesVisibility' Value='Horizontal'/>
    <Setter Property='HeadersVisibility' Value='Column'/>
    <Setter Property='RowHeaderWidth' Value='0'/>
  </Style>
  <Style TargetType='DataGridColumnHeader'>
    <Setter Property='Background' Value='{DynamicResource KH.Input}'/>
    <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource KH.Border}'/>
    <Setter Property='BorderThickness' Value='0,0,1,1'/>
    <Setter Property='Padding' Value='8,6'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
  </Style>
  <Style TargetType='DataGridCell'>
    <Setter Property='Padding' Value='6,4'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='DataGridCell'>
          <Border Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'><ContentPresenter VerticalAlignment='Center'/></Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
    <Style.Triggers>
      <Trigger Property='IsSelected' Value='True'>
        <Setter Property='Background' Value='{DynamicResource KH.Sel}'/>
        <Setter Property='Foreground' Value='{DynamicResource KH.Text}'/>
      </Trigger>
    </Style.Triggers>
  </Style>
</ResourceDictionary>";
    }
}
