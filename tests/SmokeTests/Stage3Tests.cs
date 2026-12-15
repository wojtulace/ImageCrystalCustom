// ImageCrystal custom additions, GPL-3.0-or-later.
using ImageGlass;
using ImageGlass.Base;
using ImageGlass.Base.PhotoBox;
using ImageGlass.Settings;
using ImageMagick;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

internal static partial class SmokeTests
{
    private static void TestStage3Tabs(string fixtures)
    {
        // 1. Default tab hotkeys & no Ctrl+W collision with MnuExit
        var defaults = FrmMain.GetDefaultMenuHotkeys();
        Check(defaults.TryGetValue(nameof(FrmMain.MnuToggleTabBar), out var toggleKeys)
            && toggleKeys.Any(k => k.KeyData == (Keys.Shift | Keys.T)),
            "MnuToggleTabBar defaults to Shift+T");
        Check(defaults.TryGetValue(nameof(FrmMain.MnuNextTab), out var nextKeys)
            && nextKeys.Any(k => k.KeyData == (Keys.Control | Keys.Tab)),
            "MnuNextTab defaults to Ctrl+Tab");
        Check(defaults.TryGetValue(nameof(FrmMain.MnuPrevTab), out var prevKeys)
            && prevKeys.Any(k => k.KeyData == (Keys.Control | Keys.Shift | Keys.Tab)),
            "MnuPrevTab defaults to Ctrl+Shift+Tab");
        Check(defaults.TryGetValue(nameof(FrmMain.MnuReopenClosedTab), out var reopenKeys)
            && reopenKeys.Any(k => k.KeyData == (Keys.Control | Keys.Shift | Keys.T)),
            "MnuReopenClosedTab defaults to Ctrl+Shift+T");
        Check(defaults.TryGetValue(nameof(FrmMain.MnuCloseTab), out var closeKeys)
            && closeKeys.Any(k => k.KeyData == (Keys.Control | Keys.W)),
            "MnuCloseTab defaults to Ctrl+W");
        Check(defaults.TryGetValue(nameof(FrmMain.MnuNewTab), out var newTabKeys) && newTabKeys.Count == 0,
            "MnuNewTab has no default hotkey binding");
        Check(defaults.TryGetValue(nameof(FrmMain.MnuExit), out var exitKeys)
            && exitKeys.All(k => k.KeyData != (Keys.Control | Keys.W)),
            "MnuExit no longer collides with Ctrl+W");

        // 2. Tab lifecycle, strict <2 visibility rule, auto-hide overlay mode, per-tab state & reopen closed tab
        var prevShowTabBar = Config.ShowTabBar;
        var prevZoomMode = Config.ZoomMode;
        Config.ShowTabBar = true;
        Config.ZoomMode = ZoomMode.ScaleToFit;

        using var form = new FrmMain();
        Local.FrmMain = form;
        try
        {
            _ = form.Handle;

            // Single tab: TabBar NEVER appears regardless of ShowTabBar
            Check(form.TabCount == 1 && !form.IsTabBarShown,
                "TabBar stays hidden when fewer than 2 tabs are open");
            form.IG_ToggleTabBar(true);
            Check(!form.IsTabBarShown,
                "TabBar remains hidden with 1 tab even after explicitly enabling ShowTabBar");

            // Configure Tab 0 with LockZoom + Smart Lock Zoom ratio + an undo action
            form.IG_SetZoomMode(nameof(ZoomMode.LockZoom));
            form.PicMain.LockedViewportWidthRatio = 0.62f;
            var recordRename = typeof(FrmMain).GetMethod("RecordUndoRename", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var hasUndoProp = typeof(FrmMain).GetProperty("HasUndoActions", BindingFlags.Instance | BindingFlags.NonPublic)!;
            recordRename.Invoke(form, ["a.png", "b.png"]);
            Check((bool)hasUndoProp.GetValue(form)!, "Tab 0 records its own Undo action");

            // Open Tab 1 -> TabBar appears (pinned) and Tab 1 starts fresh with default ZoomMode and empty Undo stack
            form.IG_NewTab();
            Check(form.TabCount == 2 && form.ActiveTabIndex == 1,
                "IG_NewTab creates a second tab and activates it");
            Check(form.IsTabBarShown && !form.TabBar.IsOverlayMode && form.TabBar.Dock == DockStyle.Top,
                "TabBar appears docked in its Layout position once 2 tabs are open");
            Check(form.SessionZoomMode == ZoomMode.ScaleToFit && !(bool)hasUndoProp.GetValue(form)!,
                "New tab starts with default startup ZoomMode and an independent empty Undo stack");

            // Toggle ShowTabBar off -> auto-hide overlay mode (hidden until hover/touch)
            form.IG_ToggleTabBar(false);
            Check(!Config.ShowTabBar && form.TabBar.IsOverlayMode && form.TabBar.Dock == DockStyle.None && !form.IsTabBarShown,
                "Disabling ShowTabBar with 2+ tabs switches TabBar to auto-hide overlay mode without taking layout space");
            form.IG_ToggleTabBar(true);
            Check(Config.ShowTabBar && !form.TabBar.IsOverlayMode && form.IsTabBarShown,
                "Re-enabling ShowTabBar re-pins TabBar into its Layout dock");

            // Next/Prev tab cycling & per-tab state preservation
            form.IG_SetZoomMode(nameof(ZoomMode.ScaleToWidth));
            form.IG_PrevTab();
            Check(form.ActiveTabIndex == 0
                && form.SessionZoomMode == ZoomMode.LockZoom
                && form.PicMain.LockedViewportWidthRatio.HasValue
                && Math.Abs(form.PicMain.LockedViewportWidthRatio.Value - 0.62f) < 0.001f
                && (bool)hasUndoProp.GetValue(form)!,
                "Switching back to Tab 0 restores its LockZoom, Smart Lock Zoom ratio, and Undo history");

            form.IG_NextTab();
            Check(form.ActiveTabIndex == 1 && form.SessionZoomMode == ZoomMode.ScaleToWidth,
                "IG_NextTab cycles to Tab 1 and restores its independent ScaleToWidth mode");

            // Close Tab 1 -> drops to 1 tab so TabBar hides completely; ReopenClosedTab brings it back!
            form.IG_CloseTab();
            Check(form.TabCount == 1 && form.ActiveTabIndex == 0 && !form.IsTabBarShown,
                "Closing down to 1 tab immediately hides TabBar");

            form.IG_ReopenClosedTab();
            Check(form.TabCount == 2 && form.ActiveTabIndex == 1
                && form.SessionZoomMode == ZoomMode.ScaleToWidth
                && form.IsTabBarShown,
                "IG_ReopenClosedTab restores the closed tab with its ZoomMode and re-shows TabBar");

            // OpenPathInSmartTab opens a new tab when current tab already has an image,
            // and focuses the existing tab when the same file is opened again.
            var dir = Path.Combine(fixtures, "stage3-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var f1 = Path.Combine(dir, "one.png");
                var f2 = Path.Combine(dir, "two.png");
                using (var img = new MagickImage(MagickColors.SteelBlue, 8, 8))
                {
                    img.Write(f1);
                    img.Write(f2);
                }

                form.OpenPathInSmartTab(f1, disposeForegroundShell: true);
                Check(form.TabCount == 2 && form.ActiveTabIndex == 1,
                    "OpenPathInSmartTab reuses the active empty tab when no image is loaded");

                form.OpenPathInSmartTab(f2, disposeForegroundShell: true);
                Check(form.TabCount == 3 && form.ActiveTabIndex == 2 && form.IsTabBarShown,
                    "OpenPathInSmartTab opens a new tab when the current tab already has an image");

                form.OpenPathInSmartTab(f1, disposeForegroundShell: true);
                Check(form.TabCount == 3 && form.ActiveTabIndex == 1,
                    "OpenPathInSmartTab switches to the existing tab instead of duplicating an already-open file");

                // Drag-to-reorder MoveTab updates active tab index and TabBar item order without reloading
                var idBefore = form.TabBar.Tabs[1].Id;
                form.MoveTab(1, 0);
                Check(form.ActiveTabIndex == 0 && form.TabBar.Tabs[0].Id == idBefore,
                    "MoveTab reorders tabs and keeps the active tab tracked");

                // Auto-hide peek hitbox covers the full 2D height of the tab bar (not a skinny edge line)
                var peekMethod = typeof(FrmMain).GetMethod("GetTabBarPeekRegions", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var regions = ((System.Drawing.Rectangle Hotspot, System.Drawing.Rectangle Overlay))peekMethod.Invoke(form, null)!;
                Check(regions.Hotspot == regions.Overlay && regions.Hotspot.Height == form.TabBar.Height,
                    "Auto-hide TabBar hitbox matches the full 2D area of the tab bar");
            }
            finally
            {
                form.IG_Unload();
                try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
            }
        }
        finally
        {
            Config.ShowTabBar = prevShowTabBar;
            Config.ZoomMode = prevZoomMode;
            Local.Images.Dispose();
        }
    }
}
