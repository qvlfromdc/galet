using System.Linq;
using System.Text;

namespace Galet
{
    /// <summary>
    /// Structure de la fenêtre : la scène (les écrans du PC), le panneau de réglages à droite, la barre flottante en bas.
    /// Chaque ligne de réglage vient d'un des modèles ci-dessous : même hauteur, mêmes marges, même alignement partout.
    /// </summary>
    static class Layout
    {
        // ------------------------------------------------------------------ Modèles de lignes

        static string Texts(string title, string sub, string subName = null)
        {
            return "<StackPanel VerticalAlignment='Center' Margin='0,0,18,0'><TextBlock Text='" + title + "' Style='{StaticResource RowTitle}'/>" +
                (sub == null && subName == null ? "" : "<TextBlock " + (subName == null ? "" : "x:Name='" + subName + "' ") + "Text='" + sub + "' Style='{StaticResource RowSub}'/>") + "</StackPanel>";
        }

        /// <summary>Texte à gauche, contrôle à droite.</summary>
        static string Row(string texts, string control)
        {
            return "<Border Style='{StaticResource Row}'><Grid MinHeight='28'><Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
                texts + "<Grid Grid.Column='1' VerticalAlignment='Center'>" + control + "</Grid></Grid></Border>";
        }

        static string Toggle(string name, string title, string sub = null)
        {
            return Row(Texts(title, sub), "<CheckBox x:Name='" + name + "' Style='{StaticResource Switch}'/>");
        }

        static string Button(string name, string text, string style = "Btn")
        {
            return "<Button x:Name='" + name + "' Style='{StaticResource " + style + "}' Content='" + text + "'/>";
        }

        static string IconButton(string name, string glyph, string tip)
        {
            return "<Button x:Name='" + name + "' Style='{StaticResource Btn}' Padding='0' Width='42' FontWeight='Normal' FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets' Content='&#x" + glyph + ";' ToolTip='" + tip + "'/>";
        }

        /// <summary>Titre et valeur sur une ligne, curseur dessous.</summary>
        static string Slide(string name, string value, string title, string min, string max)
        {
            return "<Border Style='{StaticResource Row}' Padding='0,17,0,14'><StackPanel><Grid><TextBlock Text='" + title + "' Style='{StaticResource RowTitle}'/>" +
                "<TextBlock x:Name='" + value + "' Style='{StaticResource Value}' HorizontalAlignment='Right'/></Grid>" +
                "<Slider x:Name='" + name + "' Style='{StaticResource Sld}' Minimum='" + min + "' Maximum='" + max + "' Margin='0,10,0,0'/></StackPanel></Border>";
        }

        /// <summary>Sélecteur « Nom:valeur:Libellé » : une pastille glisse sous le choix actif. Avec fill, il prend toute la largeur.</summary>
        static string Segment(string group, bool fill, int pad, params string[] items)
        {
            var sb = new StringBuilder("<Border Style='{StaticResource SegBox}'" + (fill ? "" : " HorizontalAlignment='Left'") + "><Grid><Border Style='{StaticResource SegThumb}'/>");
            sb.Append(fill ? "<UniformGrid Rows='1'>" : "<StackPanel Orientation='Horizontal'>");
            foreach (var p in items.Select(i => i.Split(':')))
                sb.Append("<RadioButton x:Name='" + p[0] + "' Tag='" + p[1] + "' GroupName='" + group + "' Style='{StaticResource Seg}' Padding='" + pad + ",0' Content='" + p[2] + "'" + (p.Length > 3 ? " IsChecked='True'" : "") + "/>");
            return sb.Append(fill ? "</UniformGrid>" : "</StackPanel>").Append("</Grid></Border>").ToString();
        }

        static string Choice(string title, string group, params string[] items) { return Row(Texts(title, null), Segment(group, false, 11, items)); }

        static string WideChoice(string title, string sub, string group, params string[] items)
        {
            return "<Border Style='{StaticResource Row}'><StackPanel>" + Texts(title, sub) + "<Border Height='10'/>" + Segment(group, true, 0, items) + "</StackPanel></Border>";
        }

        static string Section(string title) { return "<TextBlock Text='" + title + "' Style='{StaticResource Section}'/>"; }

        static string Page(string name, string title, string content)
        {
            return "<ScrollViewer x:Name='Page" + name + "' Style='{StaticResource Scroll}' Visibility='Collapsed'><StackPanel Margin='26,28,26,30'>" +
                "<TextBlock Text='" + title + "' Style='{StaticResource Title}' Margin='0,0,0,20'/>" + content + "</StackPanel></ScrollViewer>";
        }

        // ------------------------------------------------------------------ Pages

        static string Library()
        {
            return @"
<Grid x:Name='PageLibrary' Visibility='Collapsed'>
  <Grid.RowDefinitions><RowDefinition Height='Auto'/><RowDefinition/><RowDefinition Height='Auto'/></Grid.RowDefinitions>
  <StackPanel Margin='26,28,26,0'>
    <TextBlock Text='Fonds d’écran' Style='{StaticResource Title}'/>
    <Grid Margin='0,16,0,0'>
      <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition Width='8'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
      <Button x:Name='BtnFindWallpaper' Style='{StaticResource Btn}'><StackPanel Orientation='Horizontal'><TextBlock Text='&#xE721;' Style='{StaticResource Glyph}' FontWeight='Normal' FontSize='12' Margin='0,1,9,0'/><TextBlock Text='Chercher un fond'/></StackPanel></Button>
      <Button x:Name='BtnAddWallpaper' Grid.Column='2' Style='{StaticResource PrimaryBtn}'><StackPanel Orientation='Horizontal'><TextBlock Text='&#xE710;' Style='{StaticResource Glyph}' FontWeight='Normal' FontSize='12' Margin='0,1,9,0'/><TextBlock Text='Ajouter'/></StackPanel></Button>
    </Grid>
    <Grid x:Name='SearchBar' Margin='0,16,0,0' Height='36' Visibility='Collapsed'>
      <TextBox x:Name='LibSearch' Style='{StaticResource Field}' Padding='32,0,12,0'/>
      <TextBlock Text='&#xE721;' Style='{StaticResource Glyph}' FontSize='13' Foreground='{DynamicResource SubInk}' Margin='14,0,0,0' IsHitTestVisible='False'/>
      <TextBlock x:Name='LibSearchHint' Text='Rechercher' FontSize='13.5' Foreground='{DynamicResource Faint}' VerticalAlignment='Center' Margin='39,0,0,0' IsHitTestVisible='False'/>
    </Grid>
    <Border Height='18'/>
  </StackPanel>

  <Grid Grid.Row='1'>
    <ScrollViewer x:Name='LibScroll' Style='{StaticResource Scroll}'>
      <WrapPanel x:Name='LibGrid' Margin='22,2,10,18'/>
    </ScrollViewer>
    <StackPanel x:Name='LibEmpty' VerticalAlignment='Center' Margin='34,0,34,20' Visibility='Collapsed'>
      <TextBlock Text='&#xE8B9;' Style='{StaticResource Glyph}' FontSize='30' Foreground='{DynamicResource Faint}' HorizontalAlignment='Center'/>
      <TextBlock x:Name='LibEmptyTitle' Style='{StaticResource RowTitle}' FontWeight='SemiBold' HorizontalAlignment='Center' Margin='0,14,0,0'/>
      <TextBlock x:Name='LibEmptyText' Style='{StaticResource RowSub}' TextAlignment='Center' HorizontalAlignment='Center' Margin='0,4,0,16'/>
      <Button x:Name='BtnEmpty' Style='{StaticResource PrimaryBtn}' HorizontalAlignment='Center'/>
    </StackPanel>
  </Grid>

  <StackPanel x:Name='DetailPanel' Grid.Row='2' Margin='26,0,26,22' Visibility='Collapsed'>
    <Border Style='{StaticResource Row}' Padding='0,17,0,0'>
      <StackPanel>
        <TextBlock x:Name='DetailName' Style='{StaticResource RowTitle}' FontSize='16' FontWeight='SemiBold' TextWrapping='NoWrap' TextTrimming='CharacterEllipsis'/>
        <TextBlock x:Name='DetailType' Style='{StaticResource RowSub}' FontSize='13.5'/>
        <Grid Margin='0,15,0,0'>
          <Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition Width='Auto'/><ColumnDefinition Width='8'/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>
          <Button x:Name='BtnFreeze' Grid.Column='1' Margin='8,0,0,0' Style='{StaticResource Btn}' Content='Figer'/>
          <Button x:Name='BtnApply' Style='{StaticResource PrimaryBtn}' Content='Appliquer'/>
          <Button x:Name='BtnDisableWallpaper' Style='{StaticResource Btn}' Content='Désactiver'/>
          <Grid Grid.Column='3'>" + IconButton("BtnMore", "E712", "Autres actions") + @"</Grid>
        </Grid>
      </StackPanel>
    </Border>
  </StackPanel>
</Grid>";
        }

        static string Dock()
        {
            return Page("Dock", "Dock",
                Card(Slide("DockSizeSlider", "DockSizeValue", "Taille", "0.6", "1.5") + Toggle("TglZoom", "Agrandir au survol")) +
                Card("<Border Style='{StaticResource Row}'><StackPanel><Grid><TextBlock Text='Couleur' Style='{StaticResource RowTitle}'/><TextBlock x:Name='AccentName' Style='{StaticResource Value}' HorizontalAlignment='Right'/></Grid><UniformGrid x:Name='AccentSwatches' Columns='7' Margin='-8,10,-8,-1'/></StackPanel></Border>" +
                WideChoice("Icônes", null, "iconstyle", "IconDefault:default:Origine", "IconDark:dark:Sombre", "IconTinted:tinted:Teinté", "IconClear:clear:Verre", "IconMono:mono:Mono") +
                "<StackPanel x:Name='PublicIconsRow'>" + Row(Texts("Raccourcis communs", "", "PublicIconsNote"), Button("BtnPublicIcons", "Autoriser")) + "</StackPanel>") +
                Card("<UniformGrid Columns='2' Margin='-5,5,-5,5'>" + Tile("TglDockMedia", "E8D6", "Musique") + Tile("TglRunning", "E71D", "Applis ouvertes") + Tile("TglDockClaude", "EC4A", "Limite Claude") + Tile("TglTrash", "E74D", "Corbeille") + "</UniformGrid>" +
                Row(Texts("Ajouter au dock", null), Button("BtnAddApp", "Ajouter"))));
        }

        /// <summary>Une carte arrondie : des réglages qui vont ensemble, sans trait entre eux.</summary>
        static string Card(string content)
        {
            return "<Border Style='{StaticResource Card}'><StackPanel><StackPanel.Resources><Style x:Key='Row' TargetType='Border'><Setter Property='Padding' Value='0,9'/></Style></StackPanel.Resources>" + content + "</StackPanel></Border>";
        }

        /// <summary>Une grande touche avec une image : noire quand c'est allumé.</summary>
        static string Tile(string name, string glyph, string title)
        {
            return "<CheckBox x:Name='" + name + "' Style='{StaticResource Tile}' Tag='&#x" + glyph + ";' Content='" + title + "'/>";
        }

        /// <summary>L'encoche : une ligne ; un clic sur son nom déplie la forme et la taille.</summary>
        static string Island()
        {
            return Card("<Grid MinHeight='46'><Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition Width='Auto'/></Grid.ColumnDefinitions>" +
                "<ToggleButton x:Name='IslandFold' Style='{StaticResource Fold}' Content='Encoche'/><CheckBox x:Name='TglIsland' Grid.Column='1' Style='{StaticResource Switch}'/></Grid>" +
                "<StackPanel x:Name='IslandRow'>" +
                WideChoice("Forme", null, "islandshape", "IslandNotch:encoche:Collée au bord", "IslandPill:pilule:Flottante") +
                Slide("IslandSizeSlider", "IslandSizeValue", "Taille", "0.7", "1.6") +
                Slide("IslandWidthSlider", "IslandWidthValue", "Largeur", "0.7", "1.6") + "</StackPanel>");
        }

        static string Desktop()
        {
            return Page("Widgets", "Bureau",
                Island() +
                Card("<TextBlock Text='Widgets' Style='{StaticResource RowTitle}' FontWeight='SemiBold' Margin='0,10,0,12'/>" +
                    "<UniformGrid Columns='2' Margin='-5,0,-5,5'>" + Tile("TglWWeather", "E753", "Météo") + Tile("TglWSystem", "E950", "Processeur") + Tile("TglWNetwork", "E701", "Réseau") + Tile("TglWDevices", "E83F", "Batteries") + "</UniformGrid>" +
                    "<Grid x:Name='CityRow' Margin='0,6,0,8'><Grid.ColumnDefinitions><ColumnDefinition/><ColumnDefinition Width='180'/></Grid.ColumnDefinitions><TextBlock Text='Ville' Style='{StaticResource RowTitle}' VerticalAlignment='Center'/>" +
                    "<TextBox x:Name='CityBox' Grid.Column='1' Style='{StaticResource Field}'/><TextBlock x:Name='CityHint' Grid.Column='1' Text='Ta ville' FontSize='13.5' Foreground='{DynamicResource Faint}' VerticalAlignment='Center' Margin='12,0,0,0' IsHitTestVisible='False'/></Grid>") +
                Card(Row(Texts("Dossiers", "", "FoldersInfo"), Button("BtnNewDesktopFolder", "Nouveau")) +
                    Row(Texts("Curseur", "", "CursorName"), Button("BtnCursor", "Changer")) +
                    Toggle("TglRest", "Horloge de repos")));
        }

        static string General()
        {
            return Page("Home", "Général",
                "<StackPanel x:Name='StatusRow'>" + Card(Row("<StackPanel Orientation='Horizontal' VerticalAlignment='Center'><Ellipse x:Name='StatusDot' Width='9' Height='9' Margin='1,1,11,0' VerticalAlignment='Center'/><TextBlock x:Name='StatusTitle' Style='{StaticResource RowTitle}'/></StackPanel>", Button("BtnStart", "Démarrer", "PrimaryBtn"))) + "</StackPanel>" +
                Card(WideChoice("Apparence", null, "theme", "ThemeAuto:auto:Auto", "ThemeLight:light:Clair", "ThemeDark:dark:Sombre", "ThemeWall:wall:Fond")) +
                Card(Row(Texts("Plus d’options", null), IconButton("BtnOptions", "E712", "Plus d’options"))));
        }

        /// <summary>Réglages retirés de l'interface (rangés dans « Plus d'options », ou décidés par l'appli) : gardés hors de l'écran, leur logique est intacte.</summary>
        static string Retired()
        {
            return "<StackPanel Visibility='Collapsed'><TextBlock x:Name='IntroNote'/><TextBlock x:Name='BackupInfo'/>" +
                string.Concat(new[] { "BtnIntroImage", "BtnNewDockFolder", "BtnRestart", "BtnRestoreBackup", "BtnUninstall" }.Select(n => "<Button x:Name='" + n + "'/>")) +
                string.Concat(new[] { "TglTaskbar", "TglIntro", "TglPreviews", "TglUpdate", "TglMuteWin" }.Select(n => "<CheckBox x:Name='" + n + "'/>")) + "</StackPanel>";
        }

        // ------------------------------------------------------------------ Fenêtre

        public static string Build()
        {
            return @"
<Grid xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' Background='{DynamicResource Bg}'>
  <Grid x:Name='Shell'>
    <!-- La scène : les écrans du PC -->
    <Grid x:Name='StageArea' Margin='0,0,434,0' ClipToBounds='True' Background='Transparent'>
      <Canvas x:Name='Stage'/>
      <StackPanel Orientation='Horizontal' Margin='24,20,0,0' HorizontalAlignment='Left' VerticalAlignment='Top' IsHitTestVisible='False'>
        <Image x:Name='Logo' Width='44' Height='44' RenderOptions.BitmapScalingMode='HighQuality'/>
        <TextBlock Text='Galet' Margin='12,0,0,0' FontSize='15' FontWeight='SemiBold' Foreground='{DynamicResource Ink}' VerticalAlignment='Center'/>
      </StackPanel>

      <!-- Cadrage du fond -->
      <Border x:Name='CropBar' HorizontalAlignment='Center' VerticalAlignment='Bottom' Margin='0,0,0,98' Height='52' CornerRadius='16' Background='{DynamicResource Panel}' Visibility='Collapsed'>
        <StackPanel Orientation='Horizontal' Margin='19,0,8,0'>
          <TextBlock Text='&#xE7A8;' Style='{StaticResource Glyph}' Foreground='{DynamicResource Ink}'/>
          <TextBlock x:Name='CropHint' Margin='13,0,18,0' Style='{StaticResource RowTitle}' TextWrapping='NoWrap' VerticalAlignment='Center'/>
          <Slider x:Name='CropZoom' Style='{StaticResource Sld}' Width='140' Margin='0,0,12,0' Minimum='1' Maximum='4' Value='1' LargeChange='0.25' SmallChange='0.05' VerticalAlignment='Center' ToolTip='Zoom'/>
          <Button x:Name='BtnCropAuto' Style='{StaticResource Btn}' Content='Rétablir'/>
        </StackPanel>
      </Border>

      <!-- Figer le fond sur une image -->
      <Border x:Name='FigeBar' HorizontalAlignment='Center' VerticalAlignment='Bottom' Margin='0,0,0,98' Height='52' CornerRadius='16' Background='{DynamicResource Panel}' Visibility='Collapsed'>
        <StackPanel Orientation='Horizontal' Margin='8,0,8,0'>
          " + IconButton("BtnFigePrev", "E76B", "Image précédente") + @"
          <Slider x:Name='FigeTime' Style='{StaticResource Sld}' Width='210' Margin='10,0,10,0' Minimum='0' Maximum='1' VerticalAlignment='Center' ToolTip='Moment'/>
          " + IconButton("BtnFigeNext", "E76C", "Image suivante") + @"
          <TextBlock x:Name='FigeClock' Width='62' Margin='12,0,6,0' Style='{StaticResource RowTitle}' TextWrapping='NoWrap' VerticalAlignment='Center'/>
          <Button x:Name='BtnFigeOk' Style='{StaticResource PrimaryBtn}' Content='Figer ici' Margin='0,0,8,0' VerticalAlignment='Center'/>
          <Button x:Name='BtnFigeCancel' Style='{StaticResource Btn}' Content='Annuler' VerticalAlignment='Center'/>
        </StackPanel>
      </Border>

      <!-- Navigation -->
      <Border HorizontalAlignment='Center' VerticalAlignment='Bottom' Margin='0,0,0,26' Padding='6' CornerRadius='20' Background='{DynamicResource NavBg}'>
        <Grid><Canvas><Border x:Name='NavPill' Height='42' CornerRadius='14' Background='{DynamicResource NavOn}'/></Canvas><StackPanel x:Name='Nav' Orientation='Horizontal'/></Grid>
      </Border>
    </Grid>

    <!-- Réglages -->
    <Border x:Name='Inspector' HorizontalAlignment='Right' Width='420' Margin='0,44,14,14' CornerRadius='22' Background='{DynamicResource Panel}'>
      <Grid x:Name='Pages'>" + Library() + Dock() + Desktop() + General() + @"
        <Rectangle x:Name='PageFade' Height='34' VerticalAlignment='Bottom' RadiusX='22' RadiusY='22' IsHitTestVisible='False'><Rectangle.Fill><LinearGradientBrush StartPoint='0,0' EndPoint='0,1'><GradientStop Color='{DynamicResource PanelC0}' Offset='0'/><GradientStop Color='{DynamicResource PanelC}' Offset='1'/></LinearGradientBrush></Rectangle.Fill></Rectangle>
      </Grid>
    </Border>" + Retired() + @"
  </Grid>

  <StackPanel x:Name='Caption' Orientation='Horizontal' HorizontalAlignment='Right' VerticalAlignment='Top'>
    <Button x:Name='BtnMin' Style='{StaticResource CapBtn}' Content='&#xE921;'/><Button x:Name='BtnMax' Style='{StaticResource CapBtn}' Content='&#xE922;'/><Button x:Name='BtnClose' Style='{StaticResource CloseBtn}' Content='&#xE8BB;'/>
  </StackPanel>

  <!-- Dépôt de fichiers -->
  <Grid x:Name='DropOverlay' Visibility='Collapsed' Background='{DynamicResource Shade}' IsHitTestVisible='False'>
    <Border HorizontalAlignment='Center' VerticalAlignment='Center' Background='{DynamicResource Pop}' CornerRadius='18' Padding='40,30'>
      <StackPanel><TextBlock Text='&#xE8B9;' Style='{StaticResource Glyph}' FontSize='30' Foreground='{DynamicResource Ink}' HorizontalAlignment='Center'/>
        <TextBlock Text='Dépose ici pour ajouter' FontSize='17' FontWeight='SemiBold' Foreground='{DynamicResource Ink}' Margin='0,14,0,0' HorizontalAlignment='Center'/>
        <TextBlock Text='Vidéos, images, GIF ou scènes en zip' Style='{StaticResource RowSub}' FontSize='13.5' HorizontalAlignment='Center'/></StackPanel></Border>
  </Grid>

  <!-- Notification -->
  <Border x:Name='Toast' Visibility='Collapsed' HorizontalAlignment='Center' VerticalAlignment='Top' Margin='0,20,434,0' Height='46' CornerRadius='14' Background='{DynamicResource ToastBg}'>
    <StackPanel Orientation='Horizontal' Margin='16,0,8,0'>
      <TextBlock x:Name='ToastIcon' Style='{StaticResource Glyph}' Foreground='{DynamicResource ToastInk}'/>
      <TextBlock x:Name='ToastText' Margin='11,0,10,0' VerticalAlignment='Center' Foreground='{DynamicResource ToastInk}' FontSize='14' MaxWidth='440' TextTrimming='CharacterEllipsis'/>
      <Button x:Name='ToastAction' Style='{StaticResource ToastBtn}'/>
    </StackPanel>
  </Border>

  <!-- Dialogue -->
  <Grid x:Name='Modal' Visibility='Collapsed'>
    <Border x:Name='ModalShade' Background='{DynamicResource Shade}'/>
    <Border x:Name='ModalCard' Width='404' HorizontalAlignment='Center' VerticalAlignment='Center' CornerRadius='18' Background='{DynamicResource Pop}' Padding='26,24,26,22' RenderTransformOrigin='0.5,0.5'>
      <Border.RenderTransform><ScaleTransform x:Name='ModalScale'/></Border.RenderTransform>
      <StackPanel><TextBlock x:Name='ModalTitle' Style='{StaticResource Title}' FontSize='20' TextWrapping='Wrap'/><ContentControl x:Name='ModalBody' Focusable='False' Margin='0,9,0,22'/>
        <StackPanel x:Name='ModalButtons' Orientation='Horizontal' HorizontalAlignment='Right'/></StackPanel>
    </Border>
  </Grid>
</Grid>";
        }
    }
}
