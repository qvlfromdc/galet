using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;

namespace Galet
{
    /// <summary>
    /// Figer un fond animé sur l'image de son choix : une barre de temps sous les écrans de la scène, l'image choisie
    /// s'y voit en direct. Le dock montre ensuite cette image à la place de l'animation, jusqu'à « Réanimer ».
    /// </summary>
    partial class LauncherWindow
    {
        bool figing, figFilling, figBusy;
        string figFile;
        int figWant, figShown, figTurn;
        FrameGrab figSource;
        static readonly Dictionary<string, bool> freezable = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Une vidéo, un GIF ou un fond web fait d'une vidéo ; une scène calculée n'a pas d'images à parcourir.</summary>
        static bool CanFreeze(string file)
        {
            if (file == null || !File.Exists(file)) return false;
            string kind = KindOf(file);
            if (kind == "gif") return true;
            if (!FrameGrab.Video) return false;
            if (kind == "video") return true;
            if (kind != "scene") return false;
            bool ok;
            if (freezable.TryGetValue(file, out ok)) return ok;
            try { ok = ScenePackage.Open(file, true).WebVideo != null; } catch { }
            return freezable[file] = ok;
        }

        static FrameGrab OpenFrames(string file)
        {
            string kind = KindOf(file);
            if (kind == "gif") return FrameGrab.OpenGif(file);
            if (kind == "video") return FrameGrab.OpenVideo(file, false);
            string entry = ScenePackage.Open(file, true).WebVideo;
            string tmp = Path.Combine(Path.GetTempPath(), "galet-" + Guid.NewGuid().ToString("N") + Path.GetExtension(entry));
            using (var zip = new System.IO.Compression.ZipArchive(File.OpenRead(file), System.IO.Compression.ZipArchiveMode.Read))
            using (var src = zip.GetEntry(entry).Open())
            using (var dst = File.Create(tmp)) src.CopyTo(dst);
            return FrameGrab.OpenVideo(tmp, true);
        }

        void WireFreeze()
        {
            El<Button>("BtnFreeze").Click += delegate
            {
                if (selected == null) return;
                if (WallStill.Of(cfg, selected) != null) Unfreeze(selected); else StartFiging();
            };
            El<Slider>("FigeTime").ValueChanged += delegate { if (!figFilling && figing) SeekFrame((int)Math.Round(El<Slider>("FigeTime").Value)); };
            El<Button>("BtnFigePrev").Click += delegate { StepFrame(-1); };
            El<Button>("BtnFigeNext").Click += delegate { StepFrame(1); };
            El<Button>("BtnFigeOk").Click += delegate { TakeFrame(); };
            El<Button>("BtnFigeCancel").Click += delegate { StopFiging(); };
            PreviewKeyDown += delegate (object o, KeyEventArgs e)
            {
                if (!figing || modalFrame != null) return;
                if (e.Key == Key.Escape) StopFiging();
                else if (e.Key == Key.Left) StepFrame(-1);
                else if (e.Key == Key.Right) StepFrame(1);
                else return;
                e.Handled = true;
            };
        }

        void StartFiging()
        {
            if (figing || !CanFreeze(selected)) return;
            SaveCrop();
            figing = true; figBusy = true;
            figFile = selected;
            figWant = 0; figShown = -1;
            int turn = ++figTurn;
            string file = figFile;
            FillFigeBar();
            FillCropBar();
            ShowDetails();
            Motion.In(El<Border>("FigeBar"));
            pictureWorker.Run(() => OpenFrames(file), src =>
            {
                if (turn != figTurn) { DropFrames(src); return; }
                figBusy = false;
                if (src == null) { StopFiging(); Toast("Ce fond ne peut pas être lu image par image"); return; }
                figSource = src;
                FillFigeBar();
                NextFrame();
            });
        }

        void DropFrames(FrameGrab src) { if (src != null) pictureWorker.Run(() => { src.Dispose(); return 0; }, r => Memoire.Later(1.5)); }

        void StepFrame(int by) { SeekFrame(figWant + by); }

        void SeekFrame(int index)
        {
            if (!figing || figSource == null) return;
            figWant = Math.Max(0, Math.Min(figSource.Count - 1, index));
            FillFigeBar();
            NextFrame();
        }

        /// <summary>Une seule lecture à la fois : pendant qu'on glisse, seule la dernière position demandée compte.</summary>
        void NextFrame()
        {
            if (figBusy || figSource == null || figShown == figWant) return;
            figBusy = true;
            int turn = figTurn, index = figWant;
            var src = figSource;
            pictureWorker.Run(() => src.At(index, 1280), bmp =>
            {
                if (turn != figTurn) return;
                figBusy = false;
                figShown = index;
                if (bmp != null)
                {
                    picture = new StagePicture { Full = bmp, Tiny = picture == null ? null : picture.Tiny, Aspect = (double)bmp.PixelWidth / bmp.PixelHeight };
                    foreach (var s in screens) { s.Front.Source = bmp; s.PlaceImage(picture.Aspect); }
                }
                FillFigeBar();
                NextFrame();
            });
        }

        void FillFigeBar()
        {
            bool ready = figSource != null;
            var sl = El<Slider>("FigeTime");
            figFilling = true;
            sl.Maximum = ready ? Math.Max(1, figSource.Count - 1) : 1;
            sl.Value = figWant;
            figFilling = false;
            sl.IsEnabled = ready && figSource.Count > 1;
            El<Button>("BtnFigePrev").IsEnabled = ready && figWant > 0;
            El<Button>("BtnFigeNext").IsEnabled = ready && figWant < figSource.Count - 1;
            El<Button>("BtnFigeOk").IsEnabled = ready && figShown >= 0;
            double t = ready ? figSource.TimeOf(figWant) : 0;
            El<TextBlock>("FigeClock").Text = !ready ? "…" : (int)(t / 60) + ":" + (t % 60).ToString("00.00", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));
        }

        void TakeFrame()
        {
            if (!figing || figSource == null || figShown < 0) return;
            string file = figFile, png = Path.Combine(WallStill.Folder, Guid.NewGuid().ToString("N") + ".png");
            var src = figSource;
            int index = figWant, turn = figTurn;
            El<Button>("BtnFigeOk").IsEnabled = false;
            var used = new HashSet<string>(cfg.WallpaperStills == null ? new string[0] : cfg.WallpaperStills.Values.ToArray(), StringComparer.OrdinalIgnoreCase);
            pictureWorker.Run(() =>
            {
                CleanStills(used);
                FrameGrab.SavePng(src.At(index, 0), png);
                return true;
            }, ok =>
            {
                if (turn != figTurn) return; // annulé entre-temps
                StopFiging();
                if (!ok) { Toast("Impossible d’enregistrer cette image"); return; }
                bool active = string.Equals(file, cfg.AnimatedWallpaper, StringComparison.OrdinalIgnoreCase);
                SetStill(file, png);
                Toast(active ? "Fond figé" : "Fond figé. Applique-le pour le voir sur ton bureau", true, "Annuler", () => SetStill(file, null));
            });
        }

        /// <summary>Images figées qui ne servent plus à aucun fond, un jour après (le temps d'un « Annuler »).</summary>
        static void CleanStills(HashSet<string> used)
        {
            try
            {
                if (!Directory.Exists(WallStill.Folder)) return;
                foreach (var f in Directory.GetFiles(WallStill.Folder, "*.png"))
                    if (!used.Contains(f) && File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) File.Delete(f);
            }
            catch { }
        }

        void Unfreeze(string file)
        {
            string still = WallStill.Of(cfg, file);
            SetStill(file, null);
            Toast("Le fond est de nouveau animé", true, "Annuler", () => SetStill(file, still));
        }

        void SetStill(string file, string still)
        {
            WallStill.Set(cfg, file, still);
            if (string.Equals(file, cfg.AnimatedWallpaper, StringComparison.OrdinalIgnoreCase)) WallpaperChanged();
            Save();
            ShowDetails();
            RefreshStage();
        }

        void StopFiging()
        {
            if (!figing) return;
            figing = false; figBusy = false;
            figTurn++;
            DropFrames(figSource);
            figSource = null;
            Motion.Hide(El<Border>("FigeBar"));
            stageKey = null; // la scène remontre le fond tel qu'il est
            ShowDetails();
            QueueStage();
        }
    }
}
