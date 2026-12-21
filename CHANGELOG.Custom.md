# ImageCrystal Custom — Changelog (vs stock ImageCrystal 9.9.1)

Lightweight portable **win-x64** build (framework-dependent — requires **.NET 10 Desktop Runtime** installed on the system; no bundled runtime).

---

## 1. Tab System (Windows 11 / Browser-style)
- **Custom themed tab bar (`ModernTabBar`)**:
  - Matches the active dark/light theme and Windows accent color, borderless clean styling, shows filename with full path tooltip on hover, `×` close button, and `+` new-tab button.
  - **Live drag-to-reorder tabs** with both **mouse** and **touch** (with automatic edge scrolling when the tab strip overflows).
  - **Middle-click** any hovered tab to close it.
  - **Mouse wheel** scrolls an overflowing tab strip only while hovering over the tab bar (never zooms the image underneath).
- **Integrated into `Settings → Layout`**:
  - **Tab bar** is a 4th draggable bar in the Layout map (Top/Bottom, order `0–3`).
- **Smart visibility & hybrid auto-hide overlay**:
  - **Never shown when fewer than 2 tabs are open** (0 px, regardless of settings).
  - **With 2+ tabs**: enabled = pinned in its Layout slot; disabled = completely hidden and slides out as a floating overlay without shifting the image when hovering or touching its full 2D footprint (anchored to the outer window edge when order is `0`).
  - **Hide toolbar and tab bar in Full Screen mode** automatically switches the tab bar to auto-hide peek in Full Screen (`F11`) and restores it on exit.
- **Independent per-tab state without RAM bloat**:
  - Each tab keeps its own folder/image list, active session zoom mode (including its own Smart Lock Zoom width ratio), scroll position, and Undo stack. Background tabs do not retain decoded full-size bitmaps in RAM.
- **Smart new-tab opening**:
  - Opening images from Windows Explorer (with `Allow multiple instances` off), **Open file (`Ctrl+O`)** (now supports multi-select), or dragging & dropping files onto the viewer or tab bar opens them in new tabs (or focuses an existing tab if that exact file is already open).
- **Reopen closed tabs (`Ctrl+Shift+T`)**:
  - Restores up to 25 recently closed tabs at their former index along with their zoom, scroll, and Undo state.

---

## 2. Zoom & Smart Lock Zoom
- **Default startup zoom mode: `Scale to fit`** + new **Default zoom mode on startup** selector in **Settings → Viewer → Zooming**.
- **Session/tab-scoped zoom switching**: changing zoom modes while browsing no longer overwrites the startup default in `igconfig.json`, and displays a centered in-app confirmation toast (*Scale to fit*, *Scale to fill*, *Lock zoom ratio*, etc.) at 50% duration; all centered in-app overlay alerts use 2× larger font and container sizing for crisp readability.
- **Smart Lock Zoom** (toggleable in **Settings → Viewer → Zooming**, enabled by default):
  - Preserves **horizontal viewport occupancy / side margins** across images of any resolution instead of a fixed zoom percentage — activates immediately from the first loaded image even when starting directly in `LockZoom`.
  - Uncheck in Settings for classic fixed-percentage `LockZoom`.
- Fixed upstream bug in `ViewerCanvas.SetZoomMode` where `IsZoomModeChange` was always `false`.

---

## 3. 3-State Scroll Position Toggle
- **Toolbar button + menu item + bindable hotkey**:
  - **Center (default)** — classic centered view.
  - **Always top** — every image opens anchored to the top edge.
  - **Remember** — carries normalized scroll position (`0%–100%` per scrollable axis) across images without losing position when passing through smaller non-scrollable images.
  - Restores scroll position after `Window Fit` and pauses recording while loading previews.

---

## 4. Undo, Right-Click Menu & Unlocked `Settings → Keyboard`
- **Bindable File Undo (`Ctrl+Z`)**:
  - **Undo Recycle Bin deletion** via native Windows 10/11 & Vista `$I`/`$R` parser with Unicode support and overwrite protection.
  - **Undo Rename (`F2`)** keeping the image list, gallery, and active tab title synchronized.
- **Unlocked & completed `Settings → Keyboard`**:
  - Search, edit, and reset all menu hotkeys directly from Settings without editing `igconfig.json`.
  - Full support for `Tab`-based shortcuts (`Ctrl+Tab`, `Ctrl+Shift+Tab`) in both `FrmMain.ProcessCmdKey` and `FrmHotkeyPicker`.
  - Support for binding **Middle Mouse Button (`MButton`, including modifiers like `Ctrl+MButton`)** directly in **Settings → Keyboard** (overrides default middle-click on the image without interfering with middle-click tab closing).
  - Default bindings: `Ctrl+Z` (Undo), `Shift+T` (Tab bar), `Ctrl+Tab` (Next tab), `Ctrl+Shift+Tab` (Previous tab), `Ctrl+Shift+T` (Reopen closed tab), `Ctrl+W` (Close tab — closes window on last tab; `Esc` exits the window without colliding with `Ctrl+W`).
- **Streamlined right-click context menu**:
  - Placed **Open file…** at the top, added **Settings** and **Tab bar**, kept **Undo** accessible even after deleting the last image in a folder, and moved rarely used clutter out of the context menu (still available in the main `≡` menu).
- **Sibling directory group looping & safety guards**:
  - When both **Loop back to the first image** and **Automatically switch to the next/previous sibling directory** are enabled, reaching the end of the last sibling folder wraps cleanly to the first sibling folder (`FolderA → FolderB → FolderC → FolderA`) and vice versa.
  - Refuses to jump sideways across top-level Windows user-profile/shell folders (`Desktop`, `Downloads`, `Documents`, `Pictures`, `Music`, `Videos`, etc.) and skips hidden, dot, and system directories; auto-switch folder notification displays for 2× `InAppMessageDuration`.

---

## 5. Stability, Memory & Safety Fixes (Audit of ImageCrystal 9.9.1)
- Fixed minimized offloaded image reload on viewport resize, maximize, and DPI change, plus cancellation race in `ReloadOffloadedImageAsync`.
- Hardened `NeighbourImageCache` concurrency (`DisposeOrDeferLocked`, `GetMetadata` disk I/O outside lock, case-insensitive `SingleFrameFormats`).
- Added bounds guards around `Gallery.Items.RemoveAt` for missing or deleted entries.
- Added mutex synchronization and file-stamp caching to `Config.ReloadPhotoPreferences`.
- Guarded 64-bit offsets and zero-dimension images in `MagickBitmap`, blocked additional URI schemes (`ws`/`wss`/`ftp`) in `Web2`, and hardened `PhotoSessionWriter`.

---

## 6. Lightweight GitHub Actions CI & Automated Tests
- Lightweight framework-dependent `win-x64` portable ZIP (`SelfContained=false`) with automated check verifying no `coreclr.dll` is bundled.
- Automatic GitHub Releases publishing on `v*` tags using this changelog.
- Fixed WinForms `SynchronizationContext` deadlock in `SmokeTests` and added regression suites (`Stage2Tests` and `Stage3Tests`).
