using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Galet
{
    /// <summary>
    /// Recadrage d'un fond, directement sur les écrans de la scène : on glisse l'image, on zoome à la molette ou au
    /// curseur, écran par écran. Le bureau suit dès que le geste s'arrête.
    /// </summary>
    partial class LauncherWindow
    {
        string cropFile;
        int cropScreen;
        bool cropFilling, cropDragging, cropBarShown;
        Point cropFrom;
        double cropFromX, cropFromY;
        System.Windows.Threading.DispatcherTimer cropSave;

        ScreenView CropTarget { get { return cropScreen < screens.Count ? screens[cropScreen] : null; } }

        void WireCrop()
        {
            // Molette et curseur : enregistré quand le mouvement s'arrête.
            cropSave = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
            cropSave.Tick += delegate { SaveCrop(); };
            var slider = El<Slider>("CropZoom");
            slider.ValueChanged += delegate
            {
                var s = CropTarget;
                if (cropFilling || s == null || picture == null) return;
                s.Crop.Zoom = slider.Value;
                s.Auto = false;
                s.PlaceImage(picture.Aspect);
                FillCropBar();
                cropSave.Stop(); cropSave.Start();
            };
            El<Button>("BtnCropAuto").Click += delegate
            {
                var s = CropTarget;
                if (s == null) return;
                s.Crop = new WallCrop();
                s.Auto = true;
                if (picture != null) s.PlaceImage(picture.Aspect);
                FillCropBar();
                SaveCrop();
            };
        }

        /// <summary>Gestes sur un écran de la scène (page Fonds d'écran).</summary>
        void WireCropOn(ScreenView s, int index)
        {
            var v = s.View;
            v.MouseLeftButtonDown += delegate (object o, MouseButtonEventArgs e)
            {
                if (currentPage != "Library" || selected == null) return;
                SelectCropScreen(index);
                if (picture == null || !File.Exists(selected)) return;
                cropFrom = e.GetPosition(v);
                var r = WallCrop.Place(s.Crop, picture.Aspect, s.Place.Width, s.Place.Height);
                cropFromX = r.X; cropFromY = r.Y;
                cropDragging = v.CaptureMouse();
                e.Handled = true;
            };
            v.MouseMove += delegate (object o, MouseEventArgs e)
            {
                if (!cropDragging || !v.IsMouseCaptured || picture == null) return;
                var p = e.GetPosition(v);
                var r = WallCrop.Place(s.Crop, picture.Aspect, s.Place.Width, s.Place.Height);
                double roomX = r.Width - s.Place.Width, roomY = r.Height - s.Place.Height;
                if (roomX <= 0.5 && roomY <= 0.5) return; // tout est déjà visible : il faut d'abord zoomer
                if (Math.Abs(p.X - cropFrom.X) + Math.Abs(p.Y - cropFrom.Y) < 1) return;
                if (roomX > 0.5) s.Crop.X = WallCrop.Clamp(-(cropFromX + p.X - cropFrom.X) / roomX, 0, 1);
                if (roomY > 0.5) s.Crop.Y = WallCrop.Clamp(-(cropFromY + p.Y - cropFrom.Y) / roomY, 0, 1);
                s.Auto = false;
                s.PlaceImage(picture.Aspect);
                FillCropBar();
            };
            v.MouseLeftButtonUp += delegate { v.ReleaseMouseCapture(); };
            v.LostMouseCapture += delegate { if (!cropDragging) return; cropDragging = false; SaveCrop(); };
            v.MouseWheel += delegate (object o, MouseWheelEventArgs e)
            {
                if (currentPage != "Library" || selected == null) return;
                SelectCropScreen(index);
                El<Slider>("CropZoom").Value = WallCrop.Clamp(s.Crop.Zoom * (e.Delta > 0 ? 1.08 : 1 / 1.08), 1, WallCrop.MaxZoom);
                e.Handled = true;
            };
        }

        void SelectCropScreen(int index)
        {
            if (index == cropScreen) return;
            SaveCrop(); // réglage en attente sur l'écran d'avant
            cropScreen = index;
            Sounds.Play(Sounds.Tick);
            FillCropBar();
            RefreshRings();
        }

        void FillCropBar()
        {
            var s = CropTarget;
            if (s == null) return;
            cropFilling = true;
            El<Slider>("CropZoom").Value = s.Crop.Zoom;
            cropFilling = false;
            bool fits = picture != null && s.Crop.Zoom < 1.005 && Math.Abs(picture.Aspect - s.Aspect) < 0.01;
            El<TextBlock>("CropHint").Text = fits ? "Zoome pour pouvoir cadrer" : "Glisse l’image pour la cadrer";
            El<Button>("BtnCropAuto").Visibility = s.Auto ? Visibility.Collapsed : Visibility.Visible;
            bool show = currentPage == "Library" && selected != null && !figing && File.Exists(selected);
            var bar = El<Border>("CropBar");
            if (show == cropBarShown) return;
            cropBarShown = show;
            if (show) Motion.In(bar); else Motion.Hide(bar);
        }

        void SaveCrop()
        {
            cropSave.Stop();
            var s = CropTarget;
            if (cropFile == null || capturing || s == null) return;
            var before = WallCrop.Of(cfg, cropFile, s.Mon);
            if (s.Auto ? before == null : before != null && Math.Abs(before.X - s.Crop.X) + Math.Abs(before.Y - s.Crop.Y) + Math.Abs(before.Zoom - s.Crop.Zoom) < 0.002) return;
            WallCrop.Set(cfg, cropFile, s.Mon, s.Auto ? null : s.Crop);
            Save();
        }
    }
}
