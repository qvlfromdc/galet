using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Galet
{
    /// <summary>
    /// Système visuel « Studio » du client : une seule source pour les couleurs (clair et sombre) et pour les styles
    /// des composants. Rien d'autre dans le client ne doit inventer une couleur, un rayon ou une durée.
    /// Rayons : 8 (petit), 10 (contrôle), 12 (vignette, écran), 14 (notification), 18 (dialogue), 22 (panneau).
    /// </summary>
    static class Look
    {
        public static bool Dark { get; private set; }

        public static readonly FontFamily Text = new FontFamily("Segoe UI Variable Text, Segoe UI");
        public static readonly FontFamily Display = new FontFamily("Segoe UI Variable Display, Segoe UI");
        public static readonly FontFamily Icons = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

        //                      nom            clair      sombre     modèle du thème « Fond »
        static readonly string[,] Tokens =
        {
            { "Bg",          "#ECEBE8", "#161719", "#1B4F7A" },   // la scène
            { "Panel",       "#FFFFFF", "#1C1D1F", "#12385A" },   // panneau de réglages
            { "Pop",         "#FFFFFF", "#27272B", "#174368" },   // menus, dialogues
            { "Ink",         "#1C1D1F", "#ECEBE8", "#FFF3EA" },
            { "SubInk",      "#5C5B57", "#B4B4BC", "#B4CEE2" },
            { "Faint",       "#9C9C97", "#74747D", "#8FB2CC" },
            { "CardBg",        "#F5F5F2", "#242528", "#174368" },   // cartes de réglages
            { "TileBg",        "#FFFFFF", "#303136", "#1F5078" },   // grandes touches éteintes
            { "Line",        "#EBEBE8", "#2E2E33", "#24527A" },
            { "Control",     "#EDEDEA", "#2E2E33", "#1F5078" },
            { "ControlHover","#E3E3DF", "#3A3A40", "#2A628F" },
            { "Track",       "#DCDCD8", "#3D3D44", "#336B97" },   // rails éteints : interrupteur, curseur
            { "Fill",        "#1C1D1F", "#ECEBE8", "#F2747C" },   // l'état actif, c'est l'encre
            { "FillHover",   "#34342F", "#D9D9DE", "#F88F92" },
            { "OnFill",      "#FFFFFF", "#161618", "#2B0A14" },
            { "Thumb",       "#FFFFFF", "#4A4A51", "#2F6D9B" },
            { "Accent",      "#1C1D1F", "#ECEBE8", "#F7BE9C" },   // une seule couleur, réservée à la sélection
            { "Danger",      "#C22F3A", "#F2858C", "#FFA9AB" },
            { "NavBg",       "#1C1D1F", "#2A2A2E", "#12385A" },
            { "NavInk",      "#A9A9A4", "#A0A0A9", "#B4CEE2" },
            { "NavOn",       "#FFFFFF", "#ECEBE8", "#F2747C" },
            { "NavOnInk",    "#161615", "#161618", "#2B0A14" },
            { "ToastBg",     "#161615", "#F3F3F5", "#F7C9AC" },
            { "ToastInk",    "#FFFFFF", "#161618", "#2B1218" },
            { "ToastChip",   "#3A3A37", "#DADADF", "#E9AC8B" },
            { "Bezel",       "#161615", "#050506", "#0A2136" },
            { "BezelLine",   "#161615", "#34343A", "#3A7AA8" },
            { "Shade",       "#73101013", "#99000000", "#99071A2B" }
        };

        // ------------------------------------------------------------------ Thème « Fond »

        static double Channel(double c) { return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4); }

        /// <summary>Clarté perçue (norme d'accessibilité) : deux couleurs de même clarté donnent le même contraste avec le texte.</summary>
        public static double Luminance(Color c) { return .2126 * Channel(c.R / 255.0) + .7152 * Channel(c.G / 255.0) + .0722 * Channel(c.B / 255.0); }

        public static double Contrast(Color a, Color b)
        {
            double x = Luminance(a), y = Luminance(b);
            return (Math.Max(x, y) + .05) / (Math.Min(x, y) + .05);
        }

        /// <summary>
        /// Une couleur du thème modèle (bleu et corail), passée dans la teinte du fond à clarté égale (un peu plus sombre pour les surfaces) : quel que soit le fond,
        /// les textes restent donc au moins aussi lisibles que dans ce modèle.
        /// </summary>
        static Color Retint(Color model, Color tint, bool grey, bool surface)
        {
            double h, s, v, mh, ms, mv, target = Luminance(model) * (surface ? .6 : 1); // les grandes surfaces, plus sombres et plus douces, laissent la place au fond
            Accent.ToHsv(tint.R / 255.0, tint.G / 255.0, tint.B / 255.0, out h, out s, out v);
            Accent.ToHsv(model.R / 255.0, model.G / 255.0, model.B / 255.0, out mh, out ms, out mv);
            double sat = grey ? 0 : ms * (surface ? .74 : .88), lo = 0, hi = 1;
            if (Luminance(Accent.FromHsv(h, sat, 1)) >= target)
            {
                for (int i = 0; i < 18; i++) { double m = (lo + hi) / 2; if (Luminance(Accent.FromHsv(h, sat, m)) < target) lo = m; else hi = m; }
                return Accent.FromHsv(h, sat, hi);
            }
            lo = 0; hi = sat; // teinte trop sombre par nature (un bleu) : on l'éclaircit en la délavant
            for (int i = 0; i < 18; i++) { double m = (lo + hi) / 2; if (Luminance(Accent.FromHsv(h, m, 1)) > target) lo = m; else hi = m; }
            return Accent.FromHsv(h, lo, 1);
        }

        static readonly string[] Lively = { "Ink", "Fill", "FillHover", "OnFill", "Accent", "NavOn", "NavOnInk", "ToastBg", "ToastInk", "ToastChip" };

        /// <summary>Couleur d'un élément. « wall » : thème du fond (la dominante pour les surfaces, la deuxième pour ce qui est actif).</summary>
        static Color Token(int i, bool dark, bool wall, Color[] colors)
        {
            var c = (Color)ColorConverter.ConvertFromString(Tokens[i, wall ? 3 : dark ? 2 : 1]);
            string name = Tokens[i, 0];
            if (!wall || name == "Danger" || name == "Shade") return c;
            bool lively = Array.IndexOf(Lively, name) >= 0, grey = colors == null; // fond gris : surfaces grises, et la couleur de Windows pour ce qui est actif
            return Retint(c, grey ? Accent.Get("auto", false) : colors[lively ? 1 : 0], grey && !lively, !lively && name != "SubInk" && name != "Faint" && name != "NavInk");
        }

        public static void Apply(Window w, bool dark, bool wall = false, Color[] colors = null)
        {
            Dark = dark;
            for (int i = 0; i < Tokens.GetLength(0); i++)
            {
                var c = Token(i, dark, wall, colors);
                var b = new SolidColorBrush(c);
                b.Freeze();
                w.Resources[Tokens[i, 0]] = b;
                Application.Current.Resources[Tokens[i, 0]] = b; // les menus et info-bulles vivent hors de la fenêtre
            }
            var panel = ((SolidColorBrush)w.Resources["Panel"]).Color;
            w.Resources["PanelC"] = panel;
            w.Resources["PanelC0"] = Color.FromArgb(0, panel.R, panel.G, panel.B);
            var glint = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0.25) };
            var a = ((SolidColorBrush)w.Resources["Control"]).Color;
            var z = ((SolidColorBrush)w.Resources["ControlHover"]).Color;
            glint.GradientStops.Add(new GradientStop(a, 0.3));
            glint.GradientStops.Add(new GradientStop(z, 0.5));
            glint.GradientStops.Add(new GradientStop(a, 0.7));
            glint.RelativeTransform = new TranslateTransform(-1, 0);
            w.Resources["Skeleton"] = glint; // volontairement non figé : il balaie pendant les chargements
        }

        public static void Install(Application app)
        {
            var d = (ResourceDictionary)XamlReader.Parse("<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>" + Styles + "</ResourceDictionary>");
            app.Resources.MergedDictionaries.Add(d);
        }

        // ------------------------------------------------------------------ Styles des composants

        const string Ease = "<DoubleAnimation.EasingFunction><CubicEase EasingMode='EaseOut'/></DoubleAnimation.EasingFunction>";

        /// <summary>Animation d'une valeur dans un modèle : même courbe partout (départ vif, arrivée douce, aucun rebond).</summary>
        static string Go(string target, string prop, string to, int ms)
        {
            return "<DoubleAnimation " + (target == null ? "" : "Storyboard.TargetName='" + target + "' ") + "Storyboard.TargetProperty='" + prop + "' To='" + to + "' Duration='0:0:0." + ms.ToString("000") + "'>" + Ease + "</DoubleAnimation>";
        }

        static string When(string prop, string enter, string exit)
        {
            return "<Trigger Property='" + prop + "' Value='True'><Trigger.EnterActions><BeginStoryboard><Storyboard>" + enter +
                   "</Storyboard></BeginStoryboard></Trigger.EnterActions><Trigger.ExitActions><BeginStoryboard><Storyboard>" + exit +
                   "</Storyboard></BeginStoryboard></Trigger.ExitActions></Trigger>";
        }

        static string Button(string key, string radius, string bg, string hover, string ink, string extra)
        {
            return @"
<Style x:Key='" + key + @"' TargetType='Button'>
  <Setter Property='Foreground' Value='{DynamicResource " + ink + @"}'/><Setter Property='Background' Value='" + (bg == null ? "Transparent" : "{DynamicResource " + bg + "}") + @"'/>
  <Setter Property='FontFamily' Value='Segoe UI Variable Text, Segoe UI'/><Setter Property='FontSize' Value='14.5'/><Setter Property='FontWeight' Value='SemiBold'/>
  <Setter Property='Height' Value='40'/><Setter Property='Padding' Value='16,0'/><Setter Property='VerticalAlignment' Value='Center'/>
  <Setter Property='Cursor' Value='Hand'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/>" + extra + @"
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Button'>
    <Grid x:Name='G' RenderTransformOrigin='0.5,0.5'><Grid.RenderTransform><ScaleTransform x:Name='S'/></Grid.RenderTransform>
      <Border CornerRadius='" + radius + @"' Background='{TemplateBinding Background}'/>
      <Border x:Name='H' CornerRadius='" + radius + @"' Background='{DynamicResource " + hover + @"}' Opacity='0'/>
      <ContentPresenter Margin='{TemplateBinding Padding}' HorizontalAlignment='{TemplateBinding HorizontalContentAlignment}' VerticalAlignment='Center' RecognizesAccessKey='False'/>
    </Grid>
    <ControlTemplate.Triggers>" +
                When("IsMouseOver", Go("H", "Opacity", "1", 120), Go("H", "Opacity", "0", 160)) +
                When("IsPressed", Go("S", "ScaleX", "0.97", 80) + Go("S", "ScaleY", "0.97", 80), Go("S", "ScaleX", "1", 160) + Go("S", "ScaleY", "1", 160)) + @"
      <Trigger Property='IsEnabled' Value='False'><Setter TargetName='G' Property='Opacity' Value='0.4'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>";
        }

        static readonly string Styles = @"
<Style x:Key='Focus'><Setter Property='Control.Template'><Setter.Value><ControlTemplate>
  <Rectangle Margin='-3' RadiusX='12' RadiusY='12' StrokeThickness='2' Stroke='{DynamicResource Ink}'/></ControlTemplate></Setter.Value></Setter></Style>

<Style x:Key='FocusNav'><Setter Property='Control.Template'><Setter.Value><ControlTemplate><Rectangle Margin='1' RadiusX='14' RadiusY='14' StrokeThickness='2' Stroke='{DynamicResource NavInk}'/></ControlTemplate></Setter.Value></Setter></Style>

<Style x:Key='Title' TargetType='TextBlock'><Setter Property='FontFamily' Value='Segoe UI Variable Display, Segoe UI'/><Setter Property='FontSize' Value='30'/><Setter Property='FontWeight' Value='SemiBold'/><Setter Property='Foreground' Value='{DynamicResource Ink}'/></Style>
<Style x:Key='Section' TargetType='TextBlock'><Setter Property='FontSize' Value='13'/><Setter Property='FontWeight' Value='SemiBold'/><Setter Property='Foreground' Value='{DynamicResource SubInk}'/><Setter Property='Margin' Value='0,30,0,11'/></Style>
<Style x:Key='RowTitle' TargetType='TextBlock'><Setter Property='FontSize' Value='16'/><Setter Property='Foreground' Value='{DynamicResource Ink}'/><Setter Property='TextWrapping' Value='Wrap'/></Style>
<Style x:Key='RowSub' TargetType='TextBlock'><Setter Property='FontSize' Value='14'/><Setter Property='Foreground' Value='{DynamicResource SubInk}'/><Setter Property='Margin' Value='0,3,0,0'/><Setter Property='TextWrapping' Value='Wrap'/><Setter Property='LineHeight' Value='19'/></Style>
<Style x:Key='Value' TargetType='TextBlock'><Setter Property='FontSize' Value='15'/><Setter Property='Foreground' Value='{DynamicResource SubInk}'/><Setter Property='Typography.NumeralAlignment' Value='Tabular'/><Setter Property='VerticalAlignment' Value='Center'/></Style>
<Style x:Key='Glyph' TargetType='TextBlock'><Setter Property='FontFamily' Value='Segoe Fluent Icons, Segoe MDL2 Assets'/><Setter Property='FontSize' Value='15'/><Setter Property='VerticalAlignment' Value='Center'/></Style>
<Style x:Key='Row' TargetType='Border'><Setter Property='BorderBrush' Value='{DynamicResource Line}'/><Setter Property='BorderThickness' Value='0,1,0,0'/><Setter Property='Padding' Value='0,17'/></Style>
" + Button("Btn", "10", "Control", "ControlHover", "Ink", "")
  + Button("PrimaryBtn", "10", "Fill", "FillHover", "OnFill", "")
  + Button("DangerBtn", "10", "Control", "ControlHover", "Danger", "")
  + Button("IconBtn", "8", null, "Control", "SubInk", @"
  <Setter Property='Width' Value='30'/><Setter Property='Height' Value='30'/><Setter Property='Padding' Value='0'/><Setter Property='FontWeight' Value='Normal'/>
  <Setter Property='FontFamily' Value='Segoe Fluent Icons, Segoe MDL2 Assets'/><Setter Property='FontSize' Value='12'/>")
  + Button("CapBtn", "0", null, "ControlHover", "SubInk", @"
  <Setter Property='Width' Value='46'/><Setter Property='Height' Value='34'/><Setter Property='Padding' Value='0'/><Setter Property='FontWeight' Value='Normal'/><Setter Property='Cursor' Value='Arrow'/><Setter Property='Focusable' Value='False'/>
  <Setter Property='FontFamily' Value='Segoe Fluent Icons, Segoe MDL2 Assets'/><Setter Property='FontSize' Value='10'/><Setter Property='VerticalAlignment' Value='Top'/>")
  + Button("ToastBtn", "9", "ToastChip", "ToastChip", "ToastInk", "<Setter Property='Height' Value='30'/><Setter Property='Padding' Value='12,0'/><Setter Property='FontSize' Value='13'/>") + @"

<Style x:Key='CloseBtn' TargetType='Button' BasedOn='{StaticResource CapBtn}'><Style.Triggers><Trigger Property='IsMouseOver' Value='True'><Setter Property='Foreground' Value='{DynamicResource Accent}'/></Trigger></Style.Triggers></Style>

<Style x:Key='Nav' TargetType='RadioButton'>
  <Setter Property='Foreground' Value='{DynamicResource NavInk}'/><Setter Property='FontSize' Value='14'/><Setter Property='FontWeight' Value='SemiBold'/><Setter Property='Cursor' Value='Hand'/>
  <Setter Property='GroupName' Value='nav'/><Setter Property='Height' Value='42'/><Setter Property='FocusVisualStyle' Value='{StaticResource FocusNav}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RadioButton'>
    <Grid x:Name='G' Background='Transparent' Opacity='0.94' RenderTransformOrigin='0.5,0.5'><Grid.RenderTransform><ScaleTransform x:Name='S'/></Grid.RenderTransform>
      <ContentPresenter Margin='14,0' VerticalAlignment='Center'/></Grid>
    <ControlTemplate.Triggers>" + When("IsPressed", Go("S", "ScaleX", "0.95", 80) + Go("S", "ScaleY", "0.95", 80), Go("S", "ScaleX", "1", 160) + Go("S", "ScaleY", "1", 160)) + @"
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Foreground' Value='White'/></Trigger>
      <Trigger Property='IsChecked' Value='True'><Setter Property='Foreground' Value='{DynamicResource NavOnInk}'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<Style x:Key='SegBox' TargetType='Border'><Setter Property='CornerRadius' Value='10'/><Setter Property='Padding' Value='3'/><Setter Property='Height' Value='42'/><Setter Property='Background' Value='{DynamicResource Control}'/><Setter Property='VerticalAlignment' Value='Center'/><Setter Property='Tag' Value='seg'/></Style>
<Style x:Key='SegThumb' TargetType='Border'><Setter Property='CornerRadius' Value='7.5'/><Setter Property='Background' Value='{DynamicResource Thumb}'/><Setter Property='HorizontalAlignment' Value='Left'/><Setter Property='Width' Value='0'/>
  <Setter Property='Effect'><Setter.Value><DropShadowEffect BlurRadius='5' ShadowDepth='1' Direction='270' Opacity='0.13'/></Setter.Value></Setter></Style>
<Style x:Key='Seg' TargetType='RadioButton'>
  <Setter Property='Foreground' Value='{DynamicResource SubInk}'/><Setter Property='FontSize' Value='14'/><Setter Property='Cursor' Value='Hand'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RadioButton'>
    <Border Background='Transparent' Padding='{TemplateBinding Padding}'>
      <Grid>
        <TextBlock Text='{TemplateBinding Content}' FontWeight='SemiBold' Opacity='0' IsHitTestVisible='False'/>
        <TextBlock x:Name='T' Text='{TemplateBinding Content}' HorizontalAlignment='Center' VerticalAlignment='Center'/>
      </Grid></Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter Property='Foreground' Value='{DynamicResource Ink}'/></Trigger>
      <Trigger Property='IsChecked' Value='True'><Setter Property='Foreground' Value='{DynamicResource Ink}'/><Setter TargetName='T' Property='FontWeight' Value='SemiBold'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<Style x:Key='Chip' TargetType='RadioButton'>
  <Setter Property='Foreground' Value='{DynamicResource Ink}'/><Setter Property='FontSize' Value='13'/><Setter Property='Cursor' Value='Hand'/><Setter Property='Height' Value='32'/><Setter Property='Margin' Value='0,0,8,8'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RadioButton'>
    <Grid RenderTransformOrigin='0.5,0.5'><Grid.RenderTransform><ScaleTransform x:Name='S'/></Grid.RenderTransform>
      <Border CornerRadius='10' Background='{DynamicResource Control}'/><Border x:Name='H' CornerRadius='10' Background='{DynamicResource ControlHover}' Opacity='0'/><Border x:Name='On' CornerRadius='10' Background='{DynamicResource Fill}' Opacity='0'/>
      <ContentPresenter Margin='13,0' VerticalAlignment='Center'/></Grid>
    <ControlTemplate.Triggers>" + When("IsMouseOver", Go("H", "Opacity", "1", 120), Go("H", "Opacity", "0", 160)) + When("IsPressed", Go("S", "ScaleX", "0.96", 80) + Go("S", "ScaleY", "0.96", 80), Go("S", "ScaleX", "1", 160) + Go("S", "ScaleY", "1", 160)) + When("IsChecked", Go("On", "Opacity", "1", 180), Go("On", "Opacity", "0", 180)) + @"
      <Trigger Property='IsChecked' Value='True'><Setter Property='Foreground' Value='{DynamicResource OnFill}'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<Style x:Key='Card' TargetType='Border'><Setter Property='Background' Value='{DynamicResource CardBg}'/><Setter Property='CornerRadius' Value='18'/><Setter Property='Padding' Value='18,8'/><Setter Property='Margin' Value='0,0,0,12'/></Style>

<Style x:Key='Fold' TargetType='ToggleButton'>
  <Setter Property='Cursor' Value='Hand'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='Foreground' Value='{DynamicResource Ink}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ToggleButton'>
    <Border Background='Transparent'><StackPanel Orientation='Horizontal' VerticalAlignment='Center'>
      <TextBlock Text='{TemplateBinding Content}' FontSize='16' FontWeight='SemiBold'/>
      <TextBlock x:Name='V' Text='&#xE70D;' Style='{StaticResource Glyph}' FontSize='11' Foreground='{DynamicResource SubInk}' Margin='9,2,0,0' RenderTransformOrigin='0.5,0.5'><TextBlock.RenderTransform><RotateTransform x:Name='R'/></TextBlock.RenderTransform></TextBlock>
    </StackPanel></Border>
    <ControlTemplate.Triggers>" + When("IsChecked", Go("R", "Angle", "180", 200), Go("R", "Angle", "0", 200)) + @"
      <Trigger Property='IsEnabled' Value='False'><Setter TargetName='V' Property='Visibility' Value='Collapsed'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<Style x:Key='Tile' TargetType='CheckBox'>
  <Setter Property='Foreground' Value='{DynamicResource Ink}'/><Setter Property='FontSize' Value='15'/><Setter Property='Cursor' Value='Hand'/><Setter Property='Height' Value='92'/><Setter Property='Margin' Value='5'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='CheckBox'>
    <Grid RenderTransformOrigin='0.5,0.5'><Grid.RenderTransform><ScaleTransform x:Name='S'/></Grid.RenderTransform>
      <Border CornerRadius='14' Background='{DynamicResource TileBg}'/><Border x:Name='H' CornerRadius='14' Background='{DynamicResource ControlHover}' Opacity='0'/><Border x:Name='On' CornerRadius='14' Background='{DynamicResource Fill}' Opacity='0'/>
      <TextBlock x:Name='Ic' Text='{TemplateBinding Tag}' Style='{StaticResource Glyph}' FontSize='24' Foreground='{TemplateBinding Foreground}' VerticalAlignment='Top' Margin='15,15,0,0'/>
      <TextBlock Text='{TemplateBinding Content}' FontWeight='SemiBold' Foreground='{TemplateBinding Foreground}' VerticalAlignment='Bottom' Margin='15,0,8,13' TextTrimming='CharacterEllipsis'/></Grid>
    <ControlTemplate.Triggers>" + When("IsMouseOver", Go("H", "Opacity", "0.6", 120), Go("H", "Opacity", "0", 160)) + When("IsPressed", Go("S", "ScaleX", "0.96", 80) + Go("S", "ScaleY", "0.96", 80), Go("S", "ScaleX", "1", 160) + Go("S", "ScaleY", "1", 160)) + When("IsChecked", Go("On", "Opacity", "1", 180), Go("On", "Opacity", "0", 180)) + @"
      <Trigger Property='Tag' Value='&#xE83F;'><Setter TargetName='Ic' Property='FontSize' Value='36'/><Setter TargetName='Ic' Property='Margin' Value='10,9,0,0'/></Trigger>
      <Trigger Property='IsChecked' Value='True'><Setter Property='Foreground' Value='{DynamicResource OnFill}'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<Style x:Key='Switch' TargetType='CheckBox'>
  <Setter Property='Cursor' Value='Hand'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='VerticalAlignment' Value='Center'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='CheckBox'>
    <Grid x:Name='G' Width='50' Height='30' Background='Transparent'>
      <Border CornerRadius='15' Background='{DynamicResource Track}'/>
      <Border x:Name='On' CornerRadius='15' Background='{DynamicResource Fill}' Opacity='0'/>
      <Grid Width='24' Height='24' Margin='3,0,0,0' HorizontalAlignment='Left'><Grid.RenderTransform><TranslateTransform x:Name='X'/></Grid.RenderTransform>
        <Ellipse Fill='White'/><Ellipse x:Name='K' Fill='{DynamicResource OnFill}' Opacity='0'/></Grid>
    </Grid>
    <ControlTemplate.Triggers>" +
                When("IsChecked", Go("X", "X", "20", 180) + Go("On", "Opacity", "1", 180) + Go("K", "Opacity", "1", 180), Go("X", "X", "0", 180) + Go("On", "Opacity", "0", 180) + Go("K", "Opacity", "0", 180)) + @"
      <Trigger Property='IsEnabled' Value='False'><Setter TargetName='G' Property='Opacity' Value='0.4'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>

<Style x:Key='SldFill' TargetType='RepeatButton'><Setter Property='Focusable' Value='False'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'>
  <Grid Background='Transparent'><Border Height='6' CornerRadius='3' Margin='0,0,-11,0' Background='{DynamicResource Fill}'/></Grid></ControlTemplate></Setter.Value></Setter></Style>
<Style x:Key='SldEmpty' TargetType='RepeatButton'><Setter Property='Focusable' Value='False'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='RepeatButton'><Border Background='Transparent'/></ControlTemplate></Setter.Value></Setter></Style>
<Style x:Key='SldThumb' TargetType='Thumb'><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Thumb'>
  <Grid Width='22' Height='22' RenderTransformOrigin='0.5,0.5'><Grid.RenderTransform><ScaleTransform x:Name='S'/></Grid.RenderTransform>
    <Ellipse Fill='White'><Ellipse.Effect><DropShadowEffect BlurRadius='5' ShadowDepth='1' Direction='270' Opacity='0.32'/></Ellipse.Effect></Ellipse></Grid>
  <ControlTemplate.Triggers>" + When("IsMouseOver", Go("S", "ScaleX", "1.12", 120) + Go("S", "ScaleY", "1.12", 120), Go("S", "ScaleX", "1", 160) + Go("S", "ScaleY", "1", 160)) + @"</ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter></Style>
<Style x:Key='Sld' TargetType='Slider'><Setter Property='Cursor' Value='Hand'/><Setter Property='IsMoveToPointEnabled' Value='True'/><Setter Property='FocusVisualStyle' Value='{StaticResource Focus}'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Slider'>
  <Grid x:Name='G' Height='24' Background='Transparent'>
    <Border Height='6' CornerRadius='3' Background='{DynamicResource Track}' VerticalAlignment='Center'/>
    <Track x:Name='PART_Track'>
      <Track.DecreaseRepeatButton><RepeatButton Command='{x:Static Slider.DecreaseLarge}' Style='{StaticResource SldFill}'/></Track.DecreaseRepeatButton>
      <Track.IncreaseRepeatButton><RepeatButton Command='{x:Static Slider.IncreaseLarge}' Style='{StaticResource SldEmpty}'/></Track.IncreaseRepeatButton>
      <Track.Thumb><Thumb Style='{StaticResource SldThumb}'/></Track.Thumb>
    </Track>
  </Grid>
  <ControlTemplate.Triggers><Trigger Property='IsEnabled' Value='False'><Setter TargetName='G' Property='Opacity' Value='0.4'/></Trigger></ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter></Style>

<Style x:Key='BarThumb' TargetType='Thumb'><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Thumb'>
  <Grid Background='Transparent'><Border Width='4' CornerRadius='2' Background='{DynamicResource Faint}' Opacity='0.7' HorizontalAlignment='Center'/></Grid></ControlTemplate></Setter.Value></Setter></Style>
<Style x:Key='Bar' TargetType='ScrollBar'>
  <Setter Property='Width' Value='12'/><Setter Property='MinWidth' Value='12'/><Setter Property='Background' Value='Transparent'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollBar'>
    <Track x:Name='PART_Track' IsDirectionReversed='True'><Track.Thumb><Thumb Style='{StaticResource BarThumb}'/></Track.Thumb></Track>
  </ControlTemplate></Setter.Value></Setter>
</Style>
<Style x:Key='Scroll' TargetType='ScrollViewer'><Setter Property='VerticalScrollBarVisibility' Value='Auto'/><Setter Property='HorizontalScrollBarVisibility' Value='Disabled'/><Setter Property='Focusable' Value='False'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ScrollViewer'>
    <Grid>
      <ScrollContentPresenter x:Name='PART_ScrollContentPresenter' Margin='{TemplateBinding Padding}' CanContentScroll='False'/>
      <ScrollBar x:Name='PART_VerticalScrollBar' Style='{StaticResource Bar}' HorizontalAlignment='Right' Margin='0,6,3,6' Opacity='0' Maximum='{TemplateBinding ScrollableHeight}' ViewportSize='{TemplateBinding ViewportHeight}'
                 Value='{Binding VerticalOffset, Mode=OneWay, RelativeSource={RelativeSource TemplatedParent}}' Visibility='{TemplateBinding ComputedVerticalScrollBarVisibility}'/>
    </Grid>
    <ControlTemplate.Triggers>" + When("IsMouseOver", Go("PART_VerticalScrollBar", "Opacity", "1", 160), Go("PART_VerticalScrollBar", "Opacity", "0", 400)) + @"</ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter></Style>

<Style x:Key='NameBox' TargetType='TextBox'>
  <Setter Property='FontSize' Value='14'/><Setter Property='Foreground' Value='{DynamicResource Ink}'/><Setter Property='CaretBrush' Value='{DynamicResource Ink}'/><Setter Property='SelectionBrush' Value='{DynamicResource Accent}'/>
  <Setter Property='Background' Value='Transparent'/><Setter Property='BorderThickness' Value='0'/><Setter Property='Padding' Value='4,3'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='TextBox'>
    <Border x:Name='Bd' CornerRadius='9' Background='{TemplateBinding Background}' BorderBrush='Transparent' BorderThickness='1.5'>
      <ScrollViewer x:Name='PART_ContentHost' VerticalAlignment='Center' HorizontalScrollBarVisibility='Hidden' VerticalScrollBarVisibility='Hidden'/></Border>
    <ControlTemplate.Triggers>
      <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Line}'/></Trigger>
      <Trigger Property='IsKeyboardFocused' Value='True'><Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource Ink}'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>
<Style x:Key='Field' TargetType='TextBox' BasedOn='{StaticResource NameBox}'><Setter Property='Background' Value='{DynamicResource Control}'/><Setter Property='Height' Value='36'/><Setter Property='Padding' Value='9,0'/><Setter Property='FontSize' Value='13.5'/></Style>

<Style TargetType='ToolTip'><Setter Property='Placement' Value='Top'/><Setter Property='VerticalOffset' Value='-4'/><Setter Property='HasDropShadow' Value='False'/><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ToolTip'>
  <Border Background='{DynamicResource ToastBg}' CornerRadius='8' Padding='10,6' MaxWidth='320'><TextBlock Text='{TemplateBinding Content}' TextWrapping='Wrap' FontFamily='Segoe UI Variable Text, Segoe UI' FontSize='12.5' Foreground='{DynamicResource ToastInk}'/></Border>
  </ControlTemplate></Setter.Value></Setter></Style>

<Style TargetType='ContextMenu'>
  <Setter Property='HasDropShadow' Value='False'/><Setter Property='Foreground' Value='{DynamicResource Ink}'/><Setter Property='FontFamily' Value='Segoe UI Variable Text, Segoe UI'/><Setter Property='FontSize' Value='14'/><Setter Property='MinWidth' Value='236'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='ContextMenu'>
    <Grid x:Name='G' Margin='14,8,14,20' Opacity='0'><Grid.RenderTransform><TranslateTransform x:Name='Y' Y='-6'/></Grid.RenderTransform>
      <Border CornerRadius='13' Background='{DynamicResource Pop}'><Border.Effect><DropShadowEffect BlurRadius='22' ShadowDepth='6' Direction='270' Opacity='0.2'/></Border.Effect></Border>
      <Border CornerRadius='13' Background='{DynamicResource Pop}' BorderBrush='{DynamicResource Line}' BorderThickness='1' Padding='5'><StackPanel IsItemsHost='True'/></Border>
    </Grid>
    <ControlTemplate.Triggers><EventTrigger RoutedEvent='FrameworkElement.Loaded'><BeginStoryboard><Storyboard>" + Go("G", "Opacity", "1", 160) + Go("Y", "Y", "0", 200) + @"</Storyboard></BeginStoryboard></EventTrigger></ControlTemplate.Triggers>
  </ControlTemplate></Setter.Value></Setter>
</Style>
<Style TargetType='MenuItem'>
  <Setter Property='Height' Value='36'/><Setter Property='Cursor' Value='Hand'/>
  <Setter Property='Template'><Setter.Value><ControlTemplate TargetType='MenuItem'>
    <Grid Background='Transparent'><Border x:Name='H' CornerRadius='8' Background='{DynamicResource Control}' Opacity='0'/>
      <StackPanel x:Name='C' Orientation='Horizontal' Margin='11,0,18,0' VerticalAlignment='Center'>
        <TextBlock Text='{Binding Tag, RelativeSource={RelativeSource TemplatedParent}}' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' FontSize='15' Width='27' VerticalAlignment='Center' Opacity='0.72'/>
        <ContentPresenter ContentSource='Header' VerticalAlignment='Center'/></StackPanel></Grid>
    <ControlTemplate.Triggers>
      <Trigger Property='IsHighlighted' Value='True'><Setter TargetName='H' Property='Opacity' Value='1'/></Trigger>
      <Trigger Property='IsEnabled' Value='False'><Setter TargetName='C' Property='Opacity' Value='0.45'/></Trigger>
    </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter>
</Style>
<Style x:Key='{x:Static MenuItem.SeparatorStyleKey}' TargetType='Separator'><Setter Property='Template'><Setter.Value><ControlTemplate TargetType='Separator'><Border Height='1' Margin='9,5' Background='{DynamicResource Line}'/></ControlTemplate></Setter.Value></Setter></Style>";
    }

    /// <summary>Le mouvement du client : mêmes durées, même courbe. Rien ne bouge si Windows a ses animations coupées.</summary>
    static class Motion
    {
        public const int Press = 120, Toggle = 180, Menu = 200, Page = 240, Dialog = 280, Camera = 360;
        static readonly IEasingFunction Out = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });
        static readonly IEasingFunction Long = Freeze(new QuinticEase { EasingMode = EasingMode.EaseOut });

        static IEasingFunction Freeze(EasingFunctionBase e) { e.Freeze(); return e; }

        public static bool Still { get { return !SystemParameters.ClientAreaAnimation; } }

        public static void To(IAnimatable target, DependencyProperty prop, double to, int ms, double? from = null, Action done = null)
        {
            if (Still) ms = 1;
            var a = new DoubleAnimation { To = to, Duration = TimeSpan.FromMilliseconds(ms), EasingFunction = ms > 300 ? Long : Out };
            if (from != null) a.From = from;
            if (done != null) a.Completed += delegate { done(); };
            target.BeginAnimation(prop, a);
        }

        /// <summary>Pose une valeur sans animation (et retire celle qui tournait).</summary>
        public static void Set(DependencyObject target, DependencyProperty prop, double v)
        {
            ((IAnimatable)target).BeginAnimation(prop, null);
            target.SetValue(prop, v);
        }

        static TranslateTransform Shift(FrameworkElement el)
        {
            var t = el.RenderTransform as TranslateTransform;
            if (t == null || t.IsFrozen) el.RenderTransform = t = new TranslateTransform();
            return t;
        }

        /// <summary>Apparition : fondu et glissement très court.</summary>
        public static void In(FrameworkElement el, int ms = Page, double dy = 10)
        {
            if (el == null) return;
            el.Visibility = Visibility.Visible;
            To(el, UIElement.OpacityProperty, 1, ms, 0);
            To(Shift(el), TranslateTransform.YProperty, 0, ms, dy);
        }

        public static void Hide(FrameworkElement el, int ms = Press, Action done = null)
        {
            if (el == null) return;
            To(el, UIElement.OpacityProperty, 0, ms, null, () =>
            {
                if (el.Opacity > 0.01) return; // réapparu entre-temps
                el.Visibility = Visibility.Collapsed;
                if (done != null) done();
            });
        }

        /// <summary>Déplie ou replie un groupe de réglages en poussant doucement la suite.</summary>
        public static void Reveal(FrameworkElement el, bool show, bool animate = true)
        {
            if (el.Tag is bool && (bool)el.Tag == show) return;
            el.Tag = show;
            el.ClipToBounds = true;
            if (!animate || Still || !el.IsVisible && !(el.Parent is UIElement && ((UIElement)el.Parent).IsVisible))
            {
                el.BeginAnimation(FrameworkElement.HeightProperty, null);
                Set(el, UIElement.OpacityProperty, show ? 1 : 0);
                el.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            double from = el.Visibility == Visibility.Visible ? el.ActualHeight : 0;
            el.Visibility = Visibility.Visible;
            el.BeginAnimation(FrameworkElement.HeightProperty, null);
            double to = 0;
            if (show)
            {
                el.Measure(new Size(((FrameworkElement)el.Parent).ActualWidth, double.PositiveInfinity));
                to = el.DesiredSize.Height - el.Margin.Top - el.Margin.Bottom;
            }
            To(el, UIElement.OpacityProperty, show ? 1 : 0, show ? Page : Press);
            To(el, FrameworkElement.HeightProperty, Math.Max(0, to), Menu, from, () =>
            {
                if (!(el.Tag is bool) || (bool)el.Tag != show) return; // changé d'avis entre-temps
                el.BeginAnimation(FrameworkElement.HeightProperty, null);
                if (!show) el.Visibility = Visibility.Collapsed;
            });
        }

        /// <summary>Défilement à la molette avec une fin amortie.</summary>
        public static void Smooth(ScrollViewer sv)
        {
            double target = 0;
            bool running = false;
            DateTime last = DateTime.UtcNow;
            EventHandler frame = null;
            frame = delegate
            {
                var now = DateTime.UtcNow;
                double dt = Math.Min(0.05, (now - last).TotalSeconds);
                last = now;
                target = Math.Max(0, Math.Min(sv.ScrollableHeight, target));
                double o = sv.VerticalOffset, n = o + (target - o) * (1 - Math.Exp(-dt * 17));
                if (Math.Abs(target - n) < 0.5) { sv.ScrollToVerticalOffset(target); CompositionTarget.Rendering -= frame; running = false; }
                else sv.ScrollToVerticalOffset(n);
            };
            sv.PreviewMouseWheel += delegate (object s, MouseWheelEventArgs e)
            {
                if (Still) return;
                e.Handled = true;
                if (!running) { target = sv.VerticalOffset; last = DateTime.UtcNow; running = true; CompositionTarget.Rendering += frame; }
                target -= e.Delta * 0.75;
            };
        }
    }

    /// <summary>Travail hors de l'interface (vignettes, images de fond). Un fil « STA » : les miniatures de l'Explorateur l'exigent.</summary>
    sealed class Worker
    {
        readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>();

        public Worker(string name)
        {
            var t = new Thread(() => { foreach (var j in jobs.GetConsumingEnumerable()) try { j(); } catch (Exception ex) { Log.Write(name + " : " + ex.Message); } })
            {
                IsBackground = true, Name = name, Priority = ThreadPriority.BelowNormal
            };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }

        public void Run<T>(Func<T> work, Action<T> done)
        {
            var ui = Dispatcher.CurrentDispatcher;
            jobs.Add(() =>
            {
                T r = default(T);
                try { r = work(); } catch (Exception ex) { Log.Write("Chargement : " + ex.Message); }
                ui.BeginInvoke(new Action(() => done(r)), DispatcherPriority.Background);
            });
        }
    }
}
