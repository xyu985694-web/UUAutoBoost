using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;

namespace UUAutoBoost
{
    public static class UiTheme
    {
        public static readonly SolidColorBrush BgWindow = BrushHex("#161830");
        public static readonly SolidColorBrush BgHeader = BrushHex("#1E2142");
        public static readonly SolidColorBrush BgCard = BrushHex("#21254A");
        public static readonly SolidColorBrush BgCardHover = BrushHex("#292E5C");
        public static readonly SolidColorBrush BgInput = BrushHex("#13152B");
        public static readonly SolidColorBrush BorderSubtle = BrushHex("#32386E");
        public static readonly SolidColorBrush BorderFocus = BrushHex("#00DCAA");

        public static readonly SolidColorBrush AccentMint = BrushHex("#00DCAA");
        public static readonly SolidColorBrush AccentMintDark = BrushHex("#00B38A");
        public static readonly SolidColorBrush AccentMintBg = BrushHex("#163B44");

        public static readonly SolidColorBrush AccentBlue = BrushHex("#4E73FF");
        public static readonly SolidColorBrush AccentBlueBg = BrushHex("#202B5E");

        public static readonly SolidColorBrush AccentAmber = BrushHex("#FFB547");
        public static readonly SolidColorBrush AccentAmberBg = BrushHex("#3D3228");

        public static readonly SolidColorBrush AccentDanger = BrushHex("#FF5C77");
        public static readonly SolidColorBrush AccentDangerBg = BrushHex("#3E2236");

        public static readonly SolidColorBrush TextPrimary = BrushHex("#F2F4FF");
        public static readonly SolidColorBrush TextSecondary = BrushHex("#9EA6CF");
        public static readonly SolidColorBrush TextMuted = BrushHex("#6B739E");
        public static readonly SolidColorBrush TextOnMint = BrushHex("#09221D");

        public static readonly FontFamily AppFont = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");
        public static readonly FontFamily MonoFont = new FontFamily("Consolas, Microsoft YaHei UI");

        private static ControlTemplate _roundedButtonTemplate;
        private static ControlTemplate _toggleSwitchTemplate;
        private static Style _darkListBoxItemStyle;

        public static SolidColorBrush BrushHex(string hex)
        {
            SolidColorBrush b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            b.Freeze();
            return b;
        }

        public static Button CreatePrimaryButton(string text, Thickness padding)
        {
            Button btn = CreateStyledButton(text, AccentMint, TextOnMint, AccentMint, padding);
            btn.FontWeight = FontWeights.SemiBold;
            return btn;
        }

        public static Button CreateSecondaryButton(string text, Thickness padding)
        {
            return CreateStyledButton(text, BgCardHover, TextPrimary, BorderSubtle, padding);
        }

        public static Button CreateDangerButton(string text, Thickness padding)
        {
            return CreateStyledButton(text, AccentDangerBg, AccentDanger, BrushHex("#69304B"), padding);
        }

        public static Button CreateGhostButton(string text, Thickness padding)
        {
            return CreateStyledButton(text, Brushes.Transparent, TextSecondary, BorderSubtle, padding);
        }

        public static Button CreateStyledButton(string text, Brush bg, Brush fg, Brush border, Thickness padding)
        {
            EnsureTemplates();
            Button btn = new Button();
            btn.Content = text;
            btn.FontFamily = AppFont;
            btn.FontSize = 13;
            btn.Padding = padding;
            btn.Background = bg;
            btn.Foreground = fg;
            btn.BorderBrush = border;
            btn.BorderThickness = new Thickness(1);
            btn.Cursor = Cursors.Hand;
            btn.Template = _roundedButtonTemplate;
            return btn;
        }

        public static CheckBox CreateToggleSwitch(bool isChecked)
        {
            EnsureTemplates();
            CheckBox cb = new CheckBox();
            cb.IsChecked = isChecked;
            cb.Cursor = Cursors.Hand;
            cb.VerticalAlignment = VerticalAlignment.Center;
            cb.Template = _toggleSwitchTemplate;
            return cb;
        }

        public static TextBox CreateTextBox(string initialText)
        {
            TextBox tb = new TextBox();
            tb.Text = initialText ?? "";
            tb.FontFamily = AppFont;
            tb.FontSize = 13;
            tb.Foreground = TextPrimary;
            tb.CaretBrush = AccentMint;
            tb.Background = BgInput;
            tb.BorderBrush = BorderSubtle;
            tb.BorderThickness = new Thickness(1);
            tb.Padding = new Thickness(10, 7, 10, 7);
            tb.VerticalContentAlignment = VerticalAlignment.Center;

            tb.GotKeyboardFocus += delegate { tb.BorderBrush = BorderFocus; };
            tb.LostKeyboardFocus += delegate { tb.BorderBrush = BorderSubtle; };
            return tb;
        }

        public static ListBox CreateDarkListBox(double height)
        {
            EnsureTemplates();
            ListBox lb = new ListBox();
            lb.Height = height;
            lb.Background = BgInput;
            lb.Foreground = TextPrimary;
            lb.BorderBrush = BorderSubtle;
            lb.BorderThickness = new Thickness(1);
            lb.FontFamily = AppFont;
            lb.FontSize = 13;
            lb.Padding = new Thickness(4);
            lb.ItemContainerStyle = _darkListBoxItemStyle;
            ScrollViewer.SetHorizontalScrollBarVisibility(lb, ScrollBarVisibility.Disabled);
            return lb;
        }

        public static Border CreateCard(Thickness padding, Thickness margin)
        {
            Border card = new Border();
            card.Background = BgCard;
            card.BorderBrush = BorderSubtle;
            card.BorderThickness = new Thickness(1);
            card.CornerRadius = new CornerRadius(10);
            card.Padding = padding;
            card.Margin = margin;
            return card;
        }

        public static TextBlock CreateLabel(string text, double size, Brush color, FontWeight weight)
        {
            TextBlock tb = new TextBlock();
            tb.Text = text;
            tb.FontFamily = AppFont;
            tb.FontSize = size;
            tb.Foreground = color;
            tb.FontWeight = weight;
            tb.VerticalAlignment = VerticalAlignment.Center;
            return tb;
        }

        private static void EnsureTemplates()
        {
            if (_roundedButtonTemplate == null)
            {
                string btnXaml = @"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='Button'>
  <Border x:Name='Bd' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
          Background='{TemplateBinding Background}'
          BorderBrush='{TemplateBinding BorderBrush}'
          BorderThickness='{TemplateBinding BorderThickness}'
          CornerRadius='7'
          Padding='{TemplateBinding Padding}'>
    <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
  </Border>
  <ControlTemplate.Triggers>
    <Trigger Property='IsMouseOver' Value='True'>
      <Setter TargetName='Bd' Property='Opacity' Value='0.88'/>
    </Trigger>
    <Trigger Property='IsPressed' Value='True'>
      <Setter TargetName='Bd' Property='Opacity' Value='0.72'/>
    </Trigger>
    <Trigger Property='IsEnabled' Value='False'>
      <Setter TargetName='Bd' Property='Opacity' Value='0.42'/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
                _roundedButtonTemplate = (ControlTemplate)XamlReader.Parse(btnXaml);
            }

            if (_toggleSwitchTemplate == null)
            {
                string toggleXaml = @"
<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' TargetType='CheckBox'>
  <Grid xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Width='44' Height='24' Background='Transparent'>
    <Border x:Name='Track' CornerRadius='12' Background='#343A6E' BorderBrush='#464E8E' BorderThickness='1'/>
    <Ellipse x:Name='Thumb' Width='18' Height='18' Fill='#E6EAFF' HorizontalAlignment='Left' Margin='3,0,0,0' VerticalAlignment='Center'/>
  </Grid>
  <ControlTemplate.Triggers>
    <Trigger Property='IsChecked' Value='True'>
      <Setter TargetName='Track' Property='Background' Value='#00DCAA'/>
      <Setter TargetName='Track' Property='BorderBrush' Value='#00DCAA'/>
      <Setter TargetName='Thumb' Property='HorizontalAlignment' Value='Right'/>
      <Setter TargetName='Thumb' Property='Margin' Value='0,0,3,0'/>
      <Setter TargetName='Thumb' Property='Fill' Value='#FFFFFF'/>
    </Trigger>
    <Trigger Property='IsEnabled' Value='False'>
      <Setter Property='Opacity' Value='0.45'/>
    </Trigger>
  </ControlTemplate.Triggers>
</ControlTemplate>";
                _toggleSwitchTemplate = (ControlTemplate)XamlReader.Parse(toggleXaml);
            }

            if (_darkListBoxItemStyle == null)
            {
                string itemStyleXaml = @"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       TargetType='ListBoxItem'>
  <Setter Property='Foreground' Value='#F2F4FF'/>
  <Setter Property='Padding' Value='9,6'/>
  <Setter Property='Margin' Value='0,1'/>
  <Setter Property='Cursor' Value='Hand'/>
  <Setter Property='Template'>
    <Setter.Value>
      <ControlTemplate TargetType='ListBoxItem'>
        <Border x:Name='Bd' Background='Transparent' CornerRadius='6' Padding='{TemplateBinding Padding}'>
          <ContentPresenter/>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property='IsMouseOver' Value='True'>
            <Setter TargetName='Bd' Property='Background' Value='#262B57'/>
          </Trigger>
          <Trigger Property='IsSelected' Value='True'>
            <Setter TargetName='Bd' Property='Background' Value='#18454D'/>
            <Setter TargetName='Bd' Property='BorderBrush' Value='#00DCAA'/>
            <Setter TargetName='Bd' Property='BorderThickness' Value='1'/>
            <Setter Property='Foreground' Value='#00DCAA'/>
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>";
                _darkListBoxItemStyle = (Style)XamlReader.Parse(itemStyleXaml);
            }
        }
    }
}
