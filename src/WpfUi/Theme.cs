// D65Cal - Copyright (C) 2026 tommaso82 - SPDX-License-Identifier: PolyForm-Strict-1.0.0
using System;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace D65Cal {
    public static class StudioTheme {
        public static readonly FontFamily UiFontFamily = new FontFamily("Inter, Segoe UI");
        public static readonly FontFamily MonoFontFamily = new FontFamily("JetBrains Mono, Cascadia Mono, Consolas");
        static ImageSource cachedAppIcon;
        static bool appIconLoaded;

        public static ImageSource AppIcon {
            get {
                if (!appIconLoaded) {
                    appIconLoaded = true;
                    cachedAppIcon = LoadAppIcon();
                }
                return cachedAppIcon;
            }
        }

        static ImageSource LoadAppIcon() {
            try {
                var asm = Assembly.GetExecutingAssembly();
                using (var s = asm.GetManifestResourceStream("D65Cal.icon.ico")) {
                    if (s != null) {
                        var ms = new MemoryStream();
                        s.CopyTo(ms);
                        ms.Position = 0;
                        var frame = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        frame.Freeze();
                        return frame;
                    }
                }
            } catch { }
            try {
                string file = Local.PathOf(@"assets\d65cal.ico");
                if (File.Exists(file)) {
                    using (var fs = File.OpenRead(file)) {
                        var ms = new MemoryStream();
                        fs.CopyTo(ms);
                        ms.Position = 0;
                        var frame = BitmapFrame.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        frame.Freeze();
                        return frame;
                    }
                }
            } catch { }
            return null;
        }

        public static bool IsDark { get; private set; }
        public static event Action ThemeChanged;

        public static Color C(string hex) {
            return (Color)ColorConverter.ConvertFromString(hex);
        }

        public static SolidColorBrush B(string hex) {
            var b = new SolidColorBrush(C(hex));
            b.Freeze();
            return b;
        }

        // Industrial metrology palette (neutral graphite dark & light studio themes)
        public static SolidColorBrush BgApp;
        public static SolidColorBrush BgSurface;
        public static SolidColorBrush BgCard;
        public static SolidColorBrush BgInput;
        public static SolidColorBrush BgHover;
        public static SolidColorBrush BorderBrush;
        public static SolidColorBrush BorderStrong;
        public static SolidColorBrush TextPrimary;
        public static SolidColorBrush TextSecondary;
        public static SolidColorBrush TextMuted;
        public static SolidColorBrush Accent;
        public static SolidColorBrush AccentSubtle;
        public static SolidColorBrush AccentText;
        public static SolidColorBrush Good;
        public static SolidColorBrush Warn;
        public static SolidColorBrush Bad;
        public static SolidColorBrush ChartBg;
        public static SolidColorBrush ChartGrid;
        public static SolidColorBrush TargetGold;
        public static SolidColorBrush ScrollTrack;
        public static SolidColorBrush ScrollThumb;
        public static SolidColorBrush ScrollThumbHover;

        public static void Apply(ResourceDictionary target, bool dark) {
            IsDark = dark;
            if (dark) {
                BgApp            = B("#18191C");
                BgSurface        = B("#202226");
                BgCard           = B("#24262B");
                BgInput          = B("#141518");
                BgHover          = B("#2E3138");
                BorderBrush      = B("#33363E");
                BorderStrong     = B("#484C57");
                TextPrimary      = B("#ECEEF2");
                TextSecondary    = B("#C5C9D1");
                TextMuted        = B("#8A8F9B");
                Accent           = B("#2B7DE9");
                AccentSubtle     = B("#1F3554");
                AccentText       = B("#FFFFFF");
                Good             = B("#2ECC71");
                Warn             = B("#E5A00D");
                Bad              = B("#E74C3C");
                ChartBg          = B("#0D0E10");
                ChartGrid        = B("#23252B");
                TargetGold       = B("#E6B84C");
                ScrollTrack      = B("#16171A");
                ScrollThumb      = B("#3A3D46");
                ScrollThumbHover = B("#535866");
            } else {
                BgApp            = B("#EAECEF");
                BgSurface        = B("#F5F6F8");
                BgCard           = B("#FFFFFF");
                BgInput          = B("#F8F9FB");
                BgHover          = B("#E2E6EC");
                BorderBrush      = B("#CFD4DC");
                BorderStrong     = B("#AEB5C2");
                TextPrimary      = B("#16181D");
                TextSecondary    = B("#343944");
                TextMuted        = B("#626977");
                Accent           = B("#1E6AD4");
                AccentSubtle     = B("#DCEAFF");
                AccentText       = B("#FFFFFF");
                Good             = B("#1E8E4B");
                Warn             = B("#B9770E");
                Bad              = B("#C82829");
                ChartBg          = B("#FCFDFF");
                ChartGrid        = B("#E3E6EC");
                TargetGold       = B("#B7791F");
                ScrollTrack      = B("#F0F2F5");
                ScrollThumb      = B("#BFC6D2");
                ScrollThumbHover = B("#96A0B2");
            }

            target["BgApp"] = BgApp;
            target["BgSurface"] = BgSurface;
            target["BgCard"] = BgCard;
            target["BgInput"] = BgInput;
            target["BgHover"] = BgHover;
            target["BorderBrush"] = BorderBrush;
            target["BorderStrong"] = BorderStrong;
            target["TextPrimary"] = TextPrimary;
            target["TextSecondary"] = TextSecondary;
            target["TextMuted"] = TextMuted;
            target["Accent"] = Accent;
            target["AccentSubtle"] = AccentSubtle;
            target["AccentText"] = AccentText;
            target["Good"] = Good;
            target["Warn"] = Warn;
            target["Bad"] = Bad;
            target["ChartBg"] = ChartBg;
            target["ChartGrid"] = ChartGrid;
            target["TargetGold"] = TargetGold;
            target["ScrollTrack"] = ScrollTrack;
            target["ScrollThumb"] = ScrollThumb;
            target["ScrollThumbHover"] = ScrollThumbHover;

            if (ThemeChanged != null) ThemeChanged();
        }

        public static ResourceDictionary BuildStyles() {
            const string xaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>

  <Style TargetType='TextBlock'>
    <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
  </Style>

  <Style TargetType='Button' x:Key='BaseButton'>
    <Setter Property='Background' Value='{DynamicResource BgCard}'/>
    <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource BorderStrong}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='10,5'/>
    <Setter Property='FontWeight' Value='Medium'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='{TemplateBinding BorderThickness}'
                  CornerRadius='2' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='bd' Property='Background' Value='{DynamicResource BgHover}'/>
            </Trigger>
            <Trigger Property='IsPressed' Value='True'>
              <Setter TargetName='bd' Property='Opacity' Value='0.82'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter TargetName='bd' Property='Opacity' Value='0.38'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='Button' BasedOn='{StaticResource BaseButton}'/>

  <Style TargetType='Button' x:Key='PrimaryButton' BasedOn='{StaticResource BaseButton}'>
    <Setter Property='Background' Value='{DynamicResource Accent}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Accent}'/>
    <Setter Property='Foreground' Value='{DynamicResource AccentText}'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='bd' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='1' CornerRadius='2' Padding='{TemplateBinding Padding}'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='bd' Property='Opacity' Value='0.9'/></Trigger>
            <Trigger Property='IsPressed' Value='True'><Setter TargetName='bd' Property='Opacity' Value='0.78'/></Trigger>
            <Trigger Property='IsEnabled' Value='False'><Setter TargetName='bd' Property='Opacity' Value='0.38'/></Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='Button' x:Key='DangerButton' BasedOn='{StaticResource PrimaryButton}'>
    <Setter Property='Background' Value='#B8292F'/>
    <Setter Property='BorderBrush' Value='#D1343B'/>
    <Setter Property='Foreground' Value='#FFFFFF'/>
  </Style>

  <Style TargetType='Button' x:Key='WarnButton' BasedOn='{StaticResource PrimaryButton}'>
    <Setter Property='Background' Value='#A66808'/>
    <Setter Property='BorderBrush' Value='#C77E0B'/>
    <Setter Property='Foreground' Value='#FFFFFF'/>
  </Style>

  <Style TargetType='Button' x:Key='ToolButton' BasedOn='{StaticResource BaseButton}'>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderBrush' Value='Transparent'/>
    <Setter Property='Padding' Value='9,4'/>
    <Setter Property='FontSize' Value='12'/>
  </Style>

  <Style TargetType='Button' x:Key='ToolButtonActive' BasedOn='{StaticResource ToolButton}'>
    <Setter Property='Background' Value='{DynamicResource AccentSubtle}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Accent}'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
  </Style>

  <Style TargetType='TextBox'>
    <Setter Property='Background' Value='{DynamicResource BgInput}'/>
    <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource TextPrimary}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource BorderStrong}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='7,4'/>
    <Setter Property='FontSize' Value='12.5'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='{TemplateBinding BorderThickness}'
                  CornerRadius='2' Padding='{TemplateBinding Padding}'>
            <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='CheckBox'>
    <Setter Property='Foreground' Value='{DynamicResource TextSecondary}'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
    <Setter Property='Margin' Value='0,3'/>
    <Setter Property='Cursor' Value='Hand'/>
  </Style>

  <Style TargetType='RadioButton'>
    <Setter Property='Foreground' Value='{DynamicResource TextSecondary}'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
    <Setter Property='Margin' Value='0,3'/>
    <Setter Property='Cursor' Value='Hand'/>
  </Style>

  <Style TargetType='ComboBox'>
    <Setter Property='Background' Value='{DynamicResource BgInput}'/>
    <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource BorderStrong}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='7,4'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='MinHeight' Value='27'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid>
            <ToggleButton x:Name='ToggleButton' Focusable='False'
                          IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'
                          ClickMode='Press' Background='{TemplateBinding Background}'
                          BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'>
              <ToggleButton.Template>
                <ControlTemplate TargetType='ToggleButton'>
                  <Border Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                          BorderThickness='{TemplateBinding BorderThickness}' CornerRadius='2'>
                    <Grid>
                      <Grid.ColumnDefinitions>
                        <ColumnDefinition Width='*'/>
                        <ColumnDefinition Width='22'/>
                      </Grid.ColumnDefinitions>
                      <Path Grid.Column='1' HorizontalAlignment='Center' VerticalAlignment='Center'
                            Data='M 0 0 L 4 4.5 L 8 0 Z' Fill='{DynamicResource TextMuted}'/>
                    </Grid>
                  </Border>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <ContentPresenter x:Name='ContentSite' IsHitTestVisible='False'
                              Content='{TemplateBinding SelectionBoxItem}'
                              ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'
                              Margin='8,2,24,2' VerticalAlignment='Center' HorizontalAlignment='Left'/>
            <Popup x:Name='Popup' Placement='Bottom' IsOpen='{TemplateBinding IsDropDownOpen}'
                   AllowsTransparency='True' Focusable='False' PopupAnimation='None'>
              <Border MinWidth='{TemplateBinding ActualWidth}' MaxHeight='{TemplateBinding MaxDropDownHeight}'
                      Background='{DynamicResource BgCard}' BorderBrush='{DynamicResource BorderStrong}'
                      BorderThickness='1' CornerRadius='2' Margin='0,1,0,0'>
                <ScrollViewer VerticalScrollBarVisibility='Auto'>
                  <StackPanel IsItemsHost='True'/>
                </ScrollViewer>
              </Border>
            </Popup>
          </Grid>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Padding' Value='8,5'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Style.Triggers>
      <Trigger Property='IsHighlighted' Value='True'>
        <Setter Property='Background' Value='{DynamicResource Accent}'/>
        <Setter Property='Foreground' Value='{DynamicResource AccentText}'/>
      </Trigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='DataGrid'>
    <Setter Property='Background' Value='{DynamicResource ChartBg}'/>
    <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
    <Setter Property='RowBackground' Value='{DynamicResource ChartBg}'/>
    <Setter Property='AlternatingRowBackground' Value='{DynamicResource BgInput}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource BorderBrush}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='GridLinesVisibility' Value='Horizontal'/>
    <Setter Property='HorizontalGridLinesBrush' Value='{DynamicResource ChartGrid}'/>
    <Setter Property='HeadersVisibility' Value='Column'/>
    <Setter Property='RowHeaderWidth' Value='0'/>
    <Setter Property='AutoGenerateColumns' Value='False'/>
    <Setter Property='IsReadOnly' Value='True'/>
    <Setter Property='CanUserAddRows' Value='False'/>
    <Setter Property='CanUserDeleteRows' Value='False'/>
    <Setter Property='FontFamily' Value='JetBrains Mono, Cascadia Mono, Consolas'/>
    <Setter Property='FontSize' Value='10.5'/>
  </Style>

  <Style TargetType='DataGridColumnHeader'>
    <Setter Property='Background' Value='{DynamicResource BgSurface}'/>
    <Setter Property='Foreground' Value='{DynamicResource TextSecondary}'/>
    <Setter Property='FontFamily' Value='Inter, Segoe UI'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Setter Property='FontSize' Value='11'/>
    <Setter Property='Padding' Value='6,4'/>
    <Setter Property='BorderBrush' Value='{DynamicResource BorderBrush}'/>
    <Setter Property='BorderThickness' Value='0,0,1,1'/>
  </Style>

  <!-- Sleek flat 8px dark/light studio ScrollBar (replaces ugly Windows classic chrome) -->
  <Style x:Key='ThinScrollThumb' TargetType='Thumb'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='IsTabStop' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Thumb'>
          <Border x:Name='thumbBd' Background='{DynamicResource ScrollThumb}' CornerRadius='3' Margin='1'/>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='thumbBd' Property='Background' Value='{DynamicResource ScrollThumbHover}'/>
            </Trigger>
            <Trigger Property='IsDragging' Value='True'>
              <Setter TargetName='thumbBd' Property='Background' Value='{DynamicResource Accent}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='ScrollPageButton' TargetType='RepeatButton'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='IsTabStop' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='RepeatButton'>
          <Rectangle Fill='Transparent'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ScrollBar'>
    <Setter Property='OverridesDefaultStyle' Value='True'/>
    <Setter Property='Background' Value='{DynamicResource ScrollTrack}'/>
    <Style.Triggers>
      <Trigger Property='Orientation' Value='Vertical'>
        <Setter Property='Width' Value='8'/>
        <Setter Property='MinWidth' Value='8'/>
        <Setter Property='Template'>
          <Setter.Value>
            <ControlTemplate TargetType='ScrollBar'>
              <Border Background='{TemplateBinding Background}'>
                <Track x:Name='PART_Track' IsDirectionReversed='True'>
                  <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPageButton}' Command='ScrollBar.PageUpCommand'/></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Style='{StaticResource ThinScrollThumb}'/></Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPageButton}' Command='ScrollBar.PageDownCommand'/></Track.IncreaseRepeatButton>
                </Track>
              </Border>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Trigger>
      <Trigger Property='Orientation' Value='Horizontal'>
        <Setter Property='Height' Value='8'/>
        <Setter Property='MinHeight' Value='8'/>
        <Setter Property='Template'>
          <Setter.Value>
            <ControlTemplate TargetType='ScrollBar'>
              <Border Background='{TemplateBinding Background}'>
                <Track x:Name='PART_Track' IsDirectionReversed='False'>
                  <Track.DecreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPageButton}' Command='ScrollBar.PageLeftCommand'/></Track.DecreaseRepeatButton>
                  <Track.Thumb><Thumb Style='{StaticResource ThinScrollThumb}'/></Track.Thumb>
                  <Track.IncreaseRepeatButton><RepeatButton Style='{StaticResource ScrollPageButton}' Command='ScrollBar.PageRightCommand'/></Track.IncreaseRepeatButton>
                </Track>
              </Border>
            </ControlTemplate>
          </Setter.Value>
        </Setter>
      </Trigger>
    </Style.Triggers>
  </Style>

  <Style TargetType='TabItem'>
    <Setter Property='Foreground' Value='{DynamicResource TextSecondary}'/>
    <Setter Property='Background' Value='{DynamicResource BgSurface}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource BorderBrush}'/>
    <Setter Property='Padding' Value='12,5'/>
    <Setter Property='FontSize' Value='12'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TabItem'>
          <Border x:Name='tabBd' Background='{TemplateBinding Background}' BorderBrush='{TemplateBinding BorderBrush}'
                  BorderThickness='1,1,1,0' Margin='0,0,2,0' Padding='{TemplateBinding Padding}'>
            <ContentPresenter ContentSource='Header' HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsSelected' Value='True'>
              <Setter TargetName='tabBd' Property='Background' Value='{DynamicResource BgCard}'/>
              <Setter TargetName='tabBd' Property='BorderBrush' Value='{DynamicResource Accent}'/>
              <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
              <Setter Property='FontWeight' Value='SemiBold'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='DataGridCell'>
    <Setter Property='Padding' Value='5,3'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Foreground' Value='{DynamicResource TextPrimary}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='DataGridCell'>
          <Border Padding='{TemplateBinding Padding}' Background='{TemplateBinding Background}'>
            <ContentPresenter VerticalAlignment='Center'/>
          </Border>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>
</ResourceDictionary>";
            var dict = (ResourceDictionary)XamlReader.Parse(xaml);
            Apply(dict, true);
            return dict;
        }
    }
}
