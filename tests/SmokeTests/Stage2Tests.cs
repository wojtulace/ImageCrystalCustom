// ImageCrystal custom additions, GPL-3.0-or-later.
using ImageGlass;
using ImageGlass.Base;
using ImageGlass.Base.PhotoBox;
using ImageGlass.Base.WinApi;
using ImageGlass.Settings;
using ImageMagick;
using System.Buffers.Binary;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;

internal static partial class SmokeTests
{
    private static byte[] BuildWin10RecycleHeader(string originalPath, long fileSize, DateTime deletedUtc)
    {
        var pathBytes = Encoding.Unicode.GetBytes(originalPath + "\0");
        var header = new byte[28 + pathBytes.Length];
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(0, 8), 2);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(8, 8), fileSize);
        BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(16, 8), deletedUtc.ToFileTimeUtc());
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(24, 4), originalPath.Length + 1);
        pathBytes.CopyTo(header, 28);
        return header;
    }

    private static void TestStage2Features(string fixtures)
    {
        // 1. Default ScaleToFit & bindable Undo hotkey override
        Config.Load();
        Check(Config.ZoomMode == ZoomMode.ScaleToFit, "Default zoom mode is ScaleToFit (Fit to Screen)");

        var defaultHotkeys = FrmMain.GetDefaultMenuHotkeys();
        Check(defaultHotkeys.TryGetValue(nameof(FrmMain.MnuUndo), out var undoDefaults)
            && undoDefaults.Any(k => k.KeyData == (System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z)),
            "MnuUndo defaults to Ctrl+Z in configurable MenuHotkeys");
        Check(defaultHotkeys.ContainsKey(nameof(FrmMain.MnuScrollPositionMode)),
            "MnuScrollPositionMode is registered in configurable MenuHotkeys");

        var buildItemsMethod = typeof(FrmSettings).GetMethod("BuildMenuHotkeyItems", BindingFlags.Static | BindingFlags.NonPublic)!;
        var serializedMenuHotkeys = BHelper.ToJson(buildItemsMethod.Invoke(null, null));
        Check(serializedMenuHotkeys.Contains("\"id\":", StringComparison.Ordinal)
            && serializedMenuHotkeys.Contains("\"label\":", StringComparison.Ordinal)
            && serializedMenuHotkeys.Contains("MnuUndo", StringComparison.Ordinal),
            "FrmSettings.BuildMenuHotkeyItems serializes id and label under BHelper.JsonOptions");

        Check(new Hotkey("MButton").KeyData == System.Windows.Forms.Keys.MButton
            && new Hotkey("Ctrl+MButton").KeyData == (System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.MButton),
            "Hotkey parser supports Middle Mouse Button (MButton) and modified combinations");

        var savedHotkeys = new Dictionary<string, List<Hotkey>>(Config.MenuHotkeys);
        try
        {
            var dict = new Dictionary<string, string>
            {
                [nameof(Config.MenuHotkeys)] = BHelper.ToJson(new Dictionary<string, string[]>
                {
                    [nameof(FrmMain.MnuUndo)] = ["Ctrl+Alt+U"],
                }),
            };
            Check(Config.SetFromJson(dict, nameof(Config.MenuHotkeys)).Done,
                "Config.SetFromJson applies MenuHotkeys overrides");
            var merged = Config.GetAllHotkeys(FrmMain.GetDefaultMenuHotkeys());
            Check(merged[nameof(FrmMain.MnuUndo)].Count == 1
                && merged[nameof(FrmMain.MnuUndo)][0].KeyData == (System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Alt | System.Windows.Forms.Keys.U),
                "Custom Undo hotkey overrides default Ctrl+Z");
        }
        finally
        {
            Config.MenuHotkeys = savedHotkeys;
        }

        // 2. Recycle Bin $I/$R parser & restore
        var dir = Path.Combine(fixtures, "stage2-" + Guid.NewGuid().ToString("N"));
        var binDir = Path.Combine(dir, "fake-recycle-bin");
        Directory.CreateDirectory(binDir);
        try
        {
            var deletedAt = DateTime.UtcNow;
            var targetPath = Path.Combine(dir, "Zdjęcie [test] 1.png");
            var headerBytes = BuildWin10RecycleHeader(targetPath, 42, deletedAt);
            Check(RecycleBinApi.TryParseRecycleBinHeader(headerBytes, out var parsedPath, out var parsedUtc)
                && string.Equals(parsedPath, targetPath, StringComparison.OrdinalIgnoreCase)
                && Math.Abs((parsedUtc - deletedAt).TotalSeconds) < 1,
                "Win10/11 Recycle Bin $I header parses Unicode path and timestamp");

            var iFile = Path.Combine(binDir, "$IABC123.png");
            var rFile = Path.Combine(binDir, "$RABC123.png");
            File.WriteAllBytes(iFile, headerBytes);
            File.WriteAllText(rFile, "restored-payload");

            Check(RecycleBinApi.TryRestoreFromDirectory(binDir, targetPath, deletedAt, out var restoreError)
                && restoreError == null
                && File.Exists(targetPath)
                && File.ReadAllText(targetPath) == "restored-payload"
                && !File.Exists(iFile) && !File.Exists(rFile),
                "RecycleBinApi restores recycled $R file to original path and cleans up $I");

            // Refuses to overwrite existing target file
            File.WriteAllBytes(iFile, headerBytes);
            File.WriteAllText(rFile, "second-payload");
            Check(!RecycleBinApi.TryRestoreFromDirectory(binDir, targetPath, deletedAt, out var existsError)
                && !string.IsNullOrEmpty(existsError)
                && File.ReadAllText(targetPath) == "restored-payload",
                "RecycleBinApi refuses to overwrite an existing file at target path");

            // 3. Scroll position 3-state cycle, session zoom mode & Rename Undo in FrmMain
            var imgA = Path.Combine(dir, "original.png");
            var imgRenamed = Path.Combine(dir, "renamed.png");
            using (var img = new MagickImage(MagickColors.SteelBlue, 40, 200)) img.Write(imgA);

            var prevScrollMode = Config.ScrollPositionMode;
            var prevZoomMode = Config.ZoomMode;
            using var form = new FrmMain();
            Local.FrmMain = form;
            try
            {
                _ = form.Handle;
                form.IG_SetZoomMode(nameof(ZoomMode.ScaleToWidth));
                Check(form.SessionZoomMode == ZoomMode.ScaleToWidth && form.PicMain.ZoomMode == ZoomMode.ScaleToWidth
                    && Config.ZoomMode == ZoomMode.ScaleToFit,
                    "Session zoom mode tracks user-selected mode without overwriting default Config.ZoomMode");

                // LockZoom smart mode preserves horizontal viewport occupancy / side margins across different resolutions
                form.PicMain.UseSmartLockZoom = true;
                form.PicMain.LockedViewportWidthRatio = 1000f / 1600f; // 300px empty margin on each side of a 1600px viewport
                var zoomFor4000 = form.PicMain.CalculateZoomFactor(ZoomMode.LockZoom, 4000f, 3000f, 1600, 900);
                var zoomFor800 = form.PicMain.CalculateZoomFactor(ZoomMode.LockZoom, 800f, 600f, 1600, 900);
                Check(Math.Abs(4000f * zoomFor4000 - 1000f) < 0.5f && Math.Abs(800f * zoomFor800 - 1000f) < 0.5f,
                    "Smart LockZoom preserves horizontal image occupancy and side margins regardless of resolution");

                // Classic LockZoom keeps fixed percentage
                form.PicMain.UseSmartLockZoom = false;
                var classicZoom = form.PicMain.CalculateZoomFactor(ZoomMode.LockZoom, 800f, 600f, 1600, 900);
                Check(Math.Abs(classicZoom - form.PicMain.ZoomFactor) < 0.0001f,
                    "Classic LockZoom keeps the fixed zoom percentage when Smart Lock Zoom is disabled");
                form.PicMain.UseSmartLockZoom = Config.EnableSmartLockZoom;

                // Default ZoomMode can be configured via Settings JSON without breaking enum serialization
                var zoomDict = new Dictionary<string, string>
                {
                    [nameof(Config.ZoomMode)] = BHelper.ToJson(nameof(ZoomMode.ScaleToFit)),
                };
                Check(Config.SetFromJson(zoomDict, nameof(Config.ZoomMode)).Done && Config.ZoomMode == ZoomMode.ScaleToFit,
                    "Config.SetFromJson applies default startup ZoomMode");

                // Cross-image remembered scroll ratio preserves each scrollable axis without clobbering unscrollable axes
                var recordRatio = typeof(FrmMain).GetMethod("RecordRememberedScrollRatio", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var getRatio = typeof(FrmMain).GetMethod("GetRememberedScrollRatio", BindingFlags.Instance | BindingFlags.NonPublic)!;
                recordRatio.Invoke(form, [null, 0.85f]);
                var ratio1 = ((float X, float Y))getRatio.Invoke(form, null)!;
                Check(Math.Abs(ratio1.X - 0.5f) < 0.001f && Math.Abs(ratio1.Y - 0.85f) < 0.001f,
                    "Remembered scroll ratio updates vertical position while keeping unscrollable horizontal axis centered");
                recordRatio.Invoke(form, [0.25f, null]);
                var ratio2 = ((float X, float Y))getRatio.Invoke(form, null)!;
                Check(Math.Abs(ratio2.X - 0.25f) < 0.001f && Math.Abs(ratio2.Y - 0.85f) < 0.001f,
                    "Remembered scroll ratio preserves vertical position when passing through non-tall images");

                form.IG_SetScrollPositionMode(ImageScrollPositionMode.Center, showMessage: false);
                Check(Config.ScrollPositionMode == ImageScrollPositionMode.Center && !form.MnuScrollPositionMode.Checked,
                    "Scroll position starts in Center (vanilla) mode");
                form.IG_CycleScrollPositionMode();
                Check(Config.ScrollPositionMode == ImageScrollPositionMode.Top && form.MnuScrollPositionMode.Checked,
                    "Scroll position cycles Center -> Top");
                form.IG_CycleScrollPositionMode();
                Check(Config.ScrollPositionMode == ImageScrollPositionMode.Remember && form.MnuScrollPositionMode.Checked,
                    "Scroll position cycles Top -> Remember");
                form.IG_CycleScrollPositionMode();
                Check(Config.ScrollPositionMode == ImageScrollPositionMode.Center && !form.MnuScrollPositionMode.Checked,
                    "Scroll position cycles Remember -> Center");

                Local.InitImageList([imgA]);
                Local.CurrentIndex = 0;
                File.Move(imgA, imgRenamed);
                Local.Images.SetFileName(0, imgRenamed);
                var recordRename = typeof(FrmMain).GetMethod("RecordUndoRename", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var hasUndoProp = typeof(FrmMain).GetProperty("HasUndoActions", BindingFlags.Instance | BindingFlags.NonPublic)!;
                recordRename.Invoke(form, [imgA, imgRenamed]);
                Check((bool)hasUndoProp.GetValue(form)!, "Rename action is recorded on Undo stack");
                form.IG_Undo();
                Check(File.Exists(imgA) && !File.Exists(imgRenamed)
                    && string.Equals(Local.Images.GetFilePath(0), imgA, StringComparison.OrdinalIgnoreCase),
                    "IG_Undo restores renamed file on disk and in the image list");

                // Sibling directory wrap-around when both LoopBack and AutoSwitchSiblingDir are enabled
                var siblingRoot = Path.Combine(dir, "siblings");
                var sibA = Path.Combine(siblingRoot, "FolderA");
                var sibHidden = Path.Combine(siblingRoot, "FolderB_Hidden");
                var sibDot = Path.Combine(siblingRoot, ".dotFolder");
                var sibEmpty = Path.Combine(siblingRoot, "FolderEmpty");
                var sibC = Path.Combine(siblingRoot, "FolderC");
                Directory.CreateDirectory(sibA);
                Directory.CreateDirectory(sibHidden);
                File.SetAttributes(sibHidden, FileAttributes.Directory | FileAttributes.Hidden);
                Directory.CreateDirectory(sibDot);
                Directory.CreateDirectory(sibEmpty);
                Directory.CreateDirectory(sibC);
                var sibAImg = Path.Combine(sibA, "a.png");
                var sibHiddenImg = Path.Combine(sibHidden, "h.png");
                var sibDotImg = Path.Combine(sibDot, "d.png");
                var sibCImg = Path.Combine(sibC, "c.png");
                File.Copy(imgA, sibAImg);
                File.Copy(imgA, sibHiddenImg);
                File.Copy(imgA, sibDotImg);
                File.Copy(imgA, sibCImg);

                var getSibling = typeof(FrmMain).GetMethod("GetSiblingDirectory", BindingFlags.Static | BindingFlags.NonPublic)!;
                var isProtected = typeof(FrmMain).GetMethod("IsProtectedSiblingBoundary", BindingFlags.Static | BindingFlags.NonPublic)!;
                var prevLoop = Config.EnableLoopBackNavigation;
                try
                {
                    var desktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                    var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                    if (!string.IsNullOrEmpty(desktop) && !string.IsNullOrEmpty(profile))
                    {
                        Check((bool)isProtected.Invoke(null, [desktop, profile])!,
                            "Sibling directory switching refuses to jump sideways out of Desktop / UserProfile roots");
                    }

                    Config.EnableLoopBackNavigation = false;
                    Local.InitImageList([sibAImg]);
                    Local.CurrentIndex = 0;
                    var skippedHidden = (string?)getSibling.Invoke(null, [1]);
                    Check(string.Equals(skippedHidden, sibC, StringComparison.OrdinalIgnoreCase),
                        "GetSiblingDirectory skips Hidden sibling directories");
                    Check(getSibling.Invoke(null, [-1]) == null,
                        "GetSiblingDirectory skips dot-prefixed sibling directories");

                    Local.InitImageList([sibCImg]);
                    Local.CurrentIndex = 0;

                    Config.EnableLoopBackNavigation = false;
                    Check(getSibling.Invoke(null, [1]) == null,
                        "GetSiblingDirectory stops at the last sibling folder when LoopBack is disabled");

                    Config.EnableLoopBackNavigation = true;
                    var wrappedNext = (string?)getSibling.Invoke(null, [1]);
                    Check(string.Equals(wrappedNext, sibA, StringComparison.OrdinalIgnoreCase),
                        "GetSiblingDirectory wraps from last sibling folder to first sibling folder when LoopBack is enabled");

                    Local.InitImageList([sibAImg]);
                    Local.CurrentIndex = 0;
                    var wrappedPrev = (string?)getSibling.Invoke(null, [-1]);
                    Check(string.Equals(wrappedPrev, sibC, StringComparison.OrdinalIgnoreCase),
                        "GetSiblingDirectory wraps backward from first sibling folder to last sibling folder when LoopBack is enabled");
                }
                finally
                {
                    Config.EnableLoopBackNavigation = prevLoop;
                }
            }
            finally
            {
                Config.ScrollPositionMode = prevScrollMode;
                Config.ZoomMode = prevZoomMode;
                Local.Images.Dispose();
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }
}
