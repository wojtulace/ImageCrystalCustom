// ImageCrystal, copyright (C) 2026 xenon. SPDX-License-Identifier: GPL-3.0-or-later
using ImageGlass;
using ImageGlass.Base.Photoing.Codecs;
using ImageGlass.Base.Services;
using ImageGlass.Settings;
using ImageMagick;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using WicNet;
using Application = System.Windows.Forms.Application;
using FormWindowState = System.Windows.Forms.FormWindowState;

internal static partial class SmokeTests
{
    private sealed class MinimizeTestViewer : FrmMain
    {
        protected override bool ShowWithoutActivation => true;
    }

    private static void TestMinimizedPhoto(string fixtures, string extension, bool minimizeDuringLoad = false)
    {
        static void WaitUntil(Func<bool> ready)
        {
            var watch = Stopwatch.StartNew();
            while (!ready() && watch.Elapsed < TimeSpan.FromSeconds(15))
            {
                Application.DoEvents();
                Thread.Sleep(5);
            }
            if (!ready()) throw new TimeoutException("Minimized photo test did not finish.");
            Application.DoEvents();
        }

        var path = Path.Combine(fixtures, "minimized-photo" + extension);
        using (var image = new MagickImage("gradient:#e01133-#1133e0",
            minimizeDuringLoad ? 2730u : 4000u, minimizeDuringLoad ? 4096u : 6000u))
        {
            image.Depth = 8;
            image.Write(path);
        }
        using var form = new MinimizeTestViewer { Size = new Size(750, 550), ShowInTaskbar = false };
        Local.FrmMain = form;
        Local.InitImageList([path]);
        Config.EnableWindowFit = false;
        form.Show();
        form.WindowState = FormWindowState.Normal;
        form.Size = new Size(750, 550);
        var viewer = form.PicMain;
        try
        {
            WaitUntil(() => viewer.IsReady);
            var load = form.ViewNextCancellableAsync(0, filePath: path);
            if (minimizeDuringLoad)
            {
                Check(Local.IsBusy && !load.IsCompleted, "minimize overlaps an in-flight photo decode");
                form.WindowState = FormWindowState.Minimized;
                WaitUntil(() => load.IsCompleted && viewer.IsImageOffloaded);
                load.GetAwaiter().GetResult();
                Check(form.WindowState == FormWindowState.Minimized && viewer.ZoomFactor < 1
                    && PhotoSessionEndpoint.ReadPath(Environment.ProcessId) == path,
                    "decode completion offloads while minimized and uses the last normal viewport");
                form.WindowState = FormWindowState.Normal;
                Application.DoEvents();
                Check(viewer.IsImageOffloaded && !viewer.ImageDestBounds.IsEmpty,
                    "restoring a photo minimized during load shows its preview without another decode");
                return;
            }
            WaitUntil(() => load.IsCompleted && PhotoSessionEndpoint.ReadPath(Environment.ProcessId) == path);
            load.GetAwaiter().GetResult();
            if (extension == ".png")
            {
                var configPath = Path.Combine(ImageGlass.Base.App.StartUpDir(), Source.UserFilename);
                var original = File.Exists(configPath) ? File.ReadAllBytes(configPath) : null;
                try
                {
                    Config.SaveMemoryOnMinimize = false;
                    Config.SavePhotoPreferences(saveMinimize: true, saveFolder: false);
                    form.WindowState = FormWindowState.Minimized;
                    Application.DoEvents();
                    Check(!viewer.IsImageOffloaded, "turning off memory saving leaves full pixels in a minimized viewer");
                    form.WindowState = FormWindowState.Normal;
                    Application.DoEvents();
                }
                finally
                {
                    if (original == null) File.Delete(configPath);
                    else File.WriteAllBytes(configPath, original);
                    Config.ReloadPhotoPreferences();
                }
            }
            viewer.SetZoomFactor(1.25f, true);
            viewer.PanTo(710, 830);
            Application.DoEvents();
            var bounds = viewer.ImageSourceBounds;
            var zoom = viewer.ZoomFactor;
            var ownerField = typeof(FrmMain).GetField("_ownedDisplayedPhoto", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var owner = (IgPhoto)ownerField.GetValue(form)!;
            Check(bounds.X > 0 && bounds.Y > 0, "minimize fixture is zoomed and panned");
            using var process = Process.GetCurrentProcess();
            var before = process.PrivateMemorySize64;
            form.WindowState = FormWindowState.Minimized;
            Application.DoEvents();
            Check(viewer.IsImageOffloaded, $"minimize switches to preview (window={form.WindowState}, busy={Local.IsBusy}, frames={Local.Metadata?.FrameCount}, viewport={viewer.ImageDestBounds}, source={viewer.SourceWidth}×{viewer.SourceHeight})");
            var previewField = typeof(ImageGlass.Viewer.ViewerCanvas).GetField("_minimizedPixels", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var preview = (WicBitmapSource)previewField.GetValue(viewer)!;
            Check(owner.IsDisposed && ownerField.GetValue(form) == null,
                "minimize releases the original decoded photo owner");
            Check((long)preview.Width * preview.Height < 1_000_000 && preview.CopyPixels().Any(value => value != 0),
                $"minimized {extension} retains a bounded populated viewport bitmap");
            process.Refresh();
            Console.WriteLine($"Minimize {extension}: viewport {preview.Width}×{preview.Height}, process private commit {before / 1048576.0:F1} → {process.PrivateMemorySize64 / 1048576.0:F1} MiB.");
            Check(PhotoSessionEndpoint.ReadPath(Environment.ProcessId) == path,
                "session path remains available while the image is offloaded");

            form.WindowState = FormWindowState.Normal;
            WaitUntil(() => form.WindowState == FormWindowState.Normal);
            Check(viewer.IsImageOffloaded && viewer.ZoomFactor == zoom && viewer.ImageSourceBounds == bounds,
                "restoring the window preserves the zoom and pan without decoding the photo");
            if (extension == ".jpg") viewer.PanTo(40, 0);
            else viewer.ZoomByDeltaToPoint(120);
            WaitUntil(() => !viewer.IsImageOffloaded);
            if (extension == ".jpg")
                Check(viewer.ZoomFactor == zoom && Math.Abs(viewer.ImageSourceBounds.X - bounds.X - 40 / zoom) < .01f
                    && viewer.ImageSourceBounds.Y == bounds.Y, "first pan reloads the original and applies input at the retained zoom and pan");
            else
                Check(viewer.ZoomFactor > zoom && viewer.ImageSourceBounds.X > 0 && viewer.ImageSourceBounds.Y > 0,
                    "first zoom reloads the original and applies input away from the unpanned corner");
            Check(ownerField.GetValue(form) is IgPhoto { IsDisposed: false }, "interactive view owns the restored full pixels");

            form.WindowState = FormWindowState.Minimized;
            Application.DoEvents();
            Check(viewer.IsImageOffloaded, "second minimize offloads the restored image again");
            form.WindowState = FormWindowState.Normal;
            WaitUntil(() => form.WindowState == FormWindowState.Normal);
            Check(viewer.IsImageOffloaded, "restoring at the same window size keeps the offloaded preview");
            form.Size = new Size(920, 680);
            WaitUntil(() => !viewer.IsImageOffloaded);
            Check(ownerField.GetValue(form) is IgPhoto { IsDisposed: false },
                "resizing a restored offloaded window reloads the full image to fit the new viewport");
        }
        finally
        {
            form.Dispose();
            Local.Images.Dispose();
            File.Delete(path);
        }
    }
}
