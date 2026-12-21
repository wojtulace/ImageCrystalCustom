// ImageCrystal modifications by xenon, 2026-10-21; see NOTICE.ImageCrystal.txt.
/*
ImageGlass Project - Image viewer for Windows
Copyright (C) 2010 - 2026 DUONG DIEU PHAP
Project homepage: https://imageglass.org

This program is free software: you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by
the Free Software Foundation, either version 3 of the License, or
(at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU General Public License for more details.

You should have received a copy of the GNU General Public License
along with this program.  If not, see <https://www.gnu.org/licenses/>.
*/
using Cysharp.Text;
using ImageGlass.Base;
using ImageGlass.Base.Diagnostics;
using ImageGlass.Base.Actions;
using ImageGlass.Base.FileSystem;
using ImageGlass.Base.PhotoBox;
using ImageGlass.Base.Photoing.Codecs;
using ImageGlass.Base.WinApi;
using ImageGlass.Gallery;
using ImageGlass.Settings;
using ImageGlass.UI;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using WicNet;

namespace ImageGlass;

public partial class FrmMain : ThemedForm
{
    public readonly ModernToolbar ToolbarContext = new();

    // cancellation tokens of synchronious task
    private CancellationTokenSource? _loadCancelTokenSrc = new();
    private readonly IProgress<ProgressReporterEventArgs> _uiReporter;
    private MovableForm? _movableForm;
    private FileFinder? _fileFinder = new();
    string? _inputFilePath;
    private bool _pendingNavigateToLast;
    private string? _pendingSwitchDirMessage;


    // variable to back up / restore window layout when changing window mode
    private bool _isFramelessBeforeFullscreen;
    private bool _isWindowFitBeforeFullscreen;
    private bool _showToolbar = true;
    private bool _showGallery = true;
    private Rectangle _windowBound;
    private FormWindowState _windowState = FormWindowState.Normal;


    public FrmMain() : base()
    {
        using var memoryPhase = MemoryProbe.Begin("ui.construct");
        InitializeComponent();
        InitializePhotoSessions();
        InitializeScrollPositionTracking();
        PicMain.OffloadedImageRequested += QueueOffloadedViewAction;
        Disposed += (_, _) => _minimizedReloadCancellation?.Cancel();
        InitializeToolbarContext();
        InitializeTabs();
        Disposed += (_, _) => SetOwnedDisplayedPhoto(null);

        // initialize UI thread reporter
        _uiReporter = new Progress<ProgressReporterEventArgs>(ReportToUIThread);
        _fileFinder.FilesEnumerated += FileFinder_FilesEnumerated;

        // update the DpiApi when DPI changed.
        EnableDpiApiUpdate = true;

        // update form settings according to user config
        SetUpFrmMainConfigs();

        // update theme icons
        OnDpiChanged();

        ApplyTheme(Config.Theme.Settings.IsDarkMode);
    }


    protected override void OnDpiChanged()
    {
        base.OnDpiChanged();
        SuspendLayout();

        // update toolbar icon size
        _ = Toolbar.UpdateThemeAsync(Config.ToolbarIconHeight);
        _ = ToolbarContext.UpdateThemeAsync(Config.ToolbarIconHeight);
        TabBar.UpdateDpiHeight();

        // update Frame Navigation toolbar state
        UpdateFrameNavToolbarButtonState();

        UpdateGallerySize();

        ResumeLayout(true);
    }


    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);

        MnuMain.CurrentDpi =
            MnuContext.CurrentDpi =
            MnuSubMenu.CurrentDpi = e.DeviceDpiNew;
    }


    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // to fix arrow keys sometimes does not regconize
        if (keyData is Keys.Up
            or Keys.Down
            or Keys.Left
            or Keys.Right)
        {
            FrmMain_KeyDown(this, new KeyEventArgs(keyData));

            return true;
        }

        // Intercept Tab-based shortcuts (e.g. Ctrl+Tab / Ctrl+Shift+Tab) before WinForms dialog navigation consumes Tab
        if ((keyData & Keys.KeyCode) == Keys.Tab
            && Config.GetHotkeyActions(CurrentMenuHotkeys, new Hotkey(keyData)).Count > 0)
        {
            FrmMain_KeyDown(this, new KeyEventArgs(keyData));
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }


    private void Application_ApplicationExit(object? sender, EventArgs e)
    {
        DisposeFileWatcher();
    }


    private void FrmMain_KeyDown(object sender, KeyEventArgs e)
    {
        //Text = new Hotkey(e.KeyData).ToString() + " - " + e.KeyValue.ToString();
        var hotkey = new Hotkey(e.KeyData);


        // 1. check if the hotkey action is special action
        #region Special actions

        var actions = Config.GetHotkeyActions(CurrentMenuHotkeys, hotkey);

        // open main menu
        if (actions.Contains(nameof(MnuMain)))
        {
            Toolbar.ShowMainMenu();
        }
        // pass the zooming/panning to PicMain for smooth transition
        else if (actions.Contains(nameof(MnuZoomIn))
            || actions.Contains(nameof(IG_ZoomIn))
            || actions.Contains(nameof(MnuZoomOut))
            || actions.Contains(nameof(IG_ZoomOut))

            || actions.Contains(nameof(MnuPanLeft))
            || actions.Contains(nameof(IG_PanLeft))
            || actions.Contains(nameof(MnuPanRight))
            || actions.Contains(nameof(IG_PanRight))
            || actions.Contains(nameof(MnuPanUp))
            || actions.Contains(nameof(IG_PanUp))
            || actions.Contains(nameof(MnuPanDown))
            || actions.Contains(nameof(IG_PanDown)))
        {
            PicMain_KeyDown(PicMain, e);
            return;
        }

        #endregion // Special actions


        // 2. check hotkey if it's from menu items
        #region Menu Hotkey

        bool CheckMenuShortcut(ToolStripMenuItem mnu)
        {
            var menuHotkeyList = Config.GetHotkey(CurrentMenuHotkeys, mnu.Name);
            var menuHotkey = menuHotkeyList.SingleOrDefault(k => k.KeyData == e.KeyData);

            if (menuHotkey != null)
            {
                // ignore invisible menu
                if (mnu.Visible) return false;

                if (mnu.HasDropDownItems)
                {
                    ShowSubMenu(mnu);
                }
                else
                {
                    mnu.PerformClick();
                }

                return true;
            }

            foreach (var child in mnu.DropDownItems.OfType<ToolStripMenuItem>())
            {
                if (IsDisposed || Disposing) return true;
                if (CheckMenuShortcut(child)) return true;
            }

            return false;
        }


        // register context menu shortcuts
        foreach (var item in MnuMain.Items.OfType<ToolStripMenuItem>())
        {
            if (IsDisposed || Disposing) return;
            if (CheckMenuShortcut(item)) return;
        }
        #endregion // Menu Hotkey

        if (IsDisposed || Disposing) return;

        // 3. check hotkey if it's from toolbar buttons
        #region Toolbar Hotkey

        var toolbarBtn = Config.ToolbarButtons.Find(btn =>
        {
            var btnHotkey = btn.Hotkeys.SingleOrDefault(k => k.KeyData == e.KeyData);
            return btnHotkey != null;
        });

        if (toolbarBtn != null && Toolbar.Items.ContainsKey(toolbarBtn.Id))
        {
            Toolbar.Items[toolbarBtn.Id].PerformClick();
        }

        #endregion // Toolbar Hotkey
    }


    private void FrmMain_KeyUp(object sender, KeyEventArgs e)
    {
        var hotkey = new Hotkey(e.KeyData);
        var actions = Config.GetHotkeyActions(CurrentMenuHotkeys, hotkey);

        // pass the zooming/panning to PicMain for smooth transition
        if (actions.Contains(nameof(MnuZoomIn))
            || actions.Contains(nameof(IG_ZoomIn))
            || actions.Contains(nameof(MnuZoomOut))
            || actions.Contains(nameof(IG_ZoomOut))

            || actions.Contains(nameof(MnuPanLeft))
            || actions.Contains(nameof(IG_PanLeft))
            || actions.Contains(nameof(MnuPanRight))
            || actions.Contains(nameof(IG_PanRight))
            || actions.Contains(nameof(MnuPanUp))
            || actions.Contains(nameof(IG_PanUp))
            || actions.Contains(nameof(MnuPanDown))
            || actions.Contains(nameof(IG_PanDown)))
        {
            PicMain_KeyUp(PicMain, e);
            return;
        }
    }


    private void Gallery_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.Buttons == MouseButtons.Left)
        {
            if (e.Item.Index == Local.CurrentIndex)
            {
                PicMain.Refresh();
            }
            else
            {
                GoToImage(e.Item.Index);
            }
        }
    }

    private void Gallery_ItemTooltipShowing(object sender, ItemTooltipShowingEventArgs e)
    {
        var langPath = "_.Metadata";

        // build tooltip content
        using var sb = ZString.CreateStringBuilder();
        sb.AppendLine(e.Item.FilePath);
        sb.AppendLine($"{Config.Language[$"{langPath}._{nameof(IgMetadata.FileSize)}"]}: {e.Item.Details.FileSizeFormated}");
        sb.AppendLine($"{Config.Language[$"{langPath}._{nameof(IgMetadata.FileLastWriteTime)}"]}: {e.Item.Details.FileLastWriteTimeFormated}");
        var tooltipLinesCount = 4;

        // FrameCount
        if (e.Item.Details.FrameCount > 1)
        {
            sb.AppendLine($"{Config.Language[$"{langPath}._{nameof(IgMetadata.FrameCount)}"]}: {e.Item.Details.FrameCount}");
            tooltipLinesCount++;
        }

        // Rating
        var rating = BHelper.FormatStarRatingText(e.Item.Details.ExifRatingPercent);
        if (!string.IsNullOrEmpty(rating))
        {
            sb.AppendLine($"{Config.Language[$"{langPath}._{nameof(IgMetadata.ExifRatingPercent)}"]}: {rating}");
            tooltipLinesCount++;
        }

        // ColorSpace
        if (!string.IsNullOrEmpty(e.Item.Details.ColorSpace))
        {
            sb.AppendLine($"{Config.Language[$"{langPath}._{nameof(IgMetadata.ColorSpace)}"]}: {e.Item.Details.ColorSpace}");
            tooltipLinesCount++;
        }

        // ColorProfile
        if (!string.IsNullOrEmpty(e.Item.Details.ColorProfile))
        {
            sb.AppendLine($"{Config.Language[$"{langPath}._{nameof(IgMetadata.ColorProfile)}"]}: {e.Item.Details.ColorProfile}");
            tooltipLinesCount++;
        }

        // ExifDateTimeOriginal
        if (e.Item.Details.ExifDateTimeOriginal != null)
        {
            sb.AppendLine($"{Config.Language[$"{langPath}._{nameof(IgMetadata.ExifDateTimeOriginal)}"]}: {BHelper.FormatDateTime(e.Item.Details.ExifDateTimeOriginal)}");
            tooltipLinesCount++;
        }

        // ExifDateTime
        if (e.Item.Details.ExifDateTime != null)
        {
            sb.AppendLine($"{Config.Language[$"{langPath}._{nameof(IgMetadata.ExifDateTime)}"]}: {BHelper.FormatDateTime(e.Item.Details.ExifDateTime)}");
            tooltipLinesCount++;
        }


        e.TooltipContent = sb.ToString();
        e.TooltipTitle = e.Item.Text + $" ({e.Item.Details.OriginalWidth:n0}×{e.Item.Details.OriginalHeight:n0})";
        e.TooltipSize = (Gallery.Tooltip as ModernTooltip)?.CalculateSize(e.TooltipContent);
    }


    private void Toolbar_ItemClicked(object? sender, ToolStripItemClickedEventArgs e)
    {
        var tagModel = e.ClickedItem.Tag as ToolbarItemTagModel;
        if (tagModel == null) return;

        // execute action
        _ = ExecuteUserActionAsync(tagModel.OnClick);
    }



    #region Image Loading functions

    /// <summary>
    /// Load images from command line arguments
    /// (<see cref="Environment.GetCommandLineArgs"/>)
    /// </summary>
    public void LoadImagesFromCmdArgs(string[] args)
    {
        var pathToLoad = Program.InputImagePathFromArgs;

        if (string.IsNullOrEmpty(pathToLoad)
            && Config.ShouldOpenLastSeenImage
            && BHelper.CheckPath(Config.LastSeenImagePath) == PathType.File)
        {
            pathToLoad = Config.LastSeenImagePath;
        }


        if (string.IsNullOrEmpty(pathToLoad))
        {
            if (Config.ShowWelcomeImage)
            {
                pathToLoad = App.StartUpDir("default.webp");
            }
            else
            {
                return;
            }
        }


        // start loading path with the foreground shell
        PrepareLoading(pathToLoad, false);
    }


    /// <summary>
    /// Prepare and loads images from the input path
    /// </summary>
    /// <param name="inputPath">
    /// The relative/absolute path of file/folder; or a protocol path
    /// </param>
    public void PrepareLoading(string inputPath, bool disposeForegroundShell)
    {
        var path = BHelper.ResolvePath(inputPath);
        if (string.IsNullOrEmpty(path)) return;

        var pathType = BHelper.CheckPath(path);
        if (pathType == PathType.Unknown) return;

        // dispose the foreground shell if requested
        if (disposeForegroundShell) Program.ForegroundShell = null;


        if (pathType == PathType.Dir)
        {
            _ = PrepareLoadingAsync([inputPath], string.Empty);
        }
        else
        {
            // load the current image
            BHelper.RunAsThread(() => _ = ViewNextCancellableAsync(0, filePath: path));

            // load images list
            LoadImageList([inputPath], path);
        }
    }


    /// <summary>
    /// Prepares and load images from the input paths
    /// </summary>
    public async Task PrepareLoadingAsync(string[] paths, string? currentFile = null)
    {
        var filePath = currentFile;

        if (string.IsNullOrEmpty(currentFile))
        {
            filePath = paths.FirstOrDefault(i => BHelper.CheckPath(i) == PathType.File);
            filePath = BHelper.ResolvePath(filePath);
        }

        if (string.IsNullOrEmpty(filePath))
        {
            // load images list
            LoadImageList(paths, currentFile ?? filePath);

            // load the current image
            await ViewNextCancellableAsync(0);
        }
        else
        {
            // load the current image
            _ = ViewNextCancellableAsync(0, filePath: filePath);

            // load images list
            LoadImageList(paths, currentFile ?? filePath);
        }
    }


    /// <summary>
    /// Gets the next or previous sibling directory relative to the current one.
    /// </summary>
    /// <param name="direction">+1 for next, -1 for previous</param>
    /// <returns>Full path of the sibling directory, or <c>null</c> if none exists.</returns>
    private static string? GetSiblingDirectory(int direction)
    {
        // prefer deriving directory from the current image path
        string? currentDir = null;

        if (Local.CurrentIndex >= 0 && Local.CurrentIndex < Local.Images.Length)
        {
            var imgPath = Local.Images.GetFilePath(Local.CurrentIndex);
            if (!string.IsNullOrEmpty(imgPath))
            {
                currentDir = Path.GetDirectoryName(imgPath);
            }
        }

        if (string.IsNullOrEmpty(currentDir))
        {
            currentDir = Local.InitialInputPath;
        }

        if (string.IsNullOrEmpty(currentDir)) return null;

        // ensure we have a directory path, not a file path
        if (File.Exists(currentDir))
        {
            currentDir = Path.GetDirectoryName(currentDir);
            if (string.IsNullOrEmpty(currentDir)) return null;
        }

        var parentDir = Directory.GetParent(currentDir)?.FullName;
        if (string.IsNullOrEmpty(parentDir)) return null;

        // Never jump sideways out of user-profile / special root folders (Desktop, Downloads, Music, Videos, Pictures, Documents)
        if (IsProtectedSiblingBoundary(currentDir, parentDir)) return null;

        try
        {
            var siblingDirs = Directory.GetDirectories(parentDir)
                .OrderBy(d => d, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var currentIndex = siblingDirs.FindIndex(d =>
                string.Equals(d, currentDir, StringComparison.OrdinalIgnoreCase));
            if (currentIndex < 0) return null;

            var step = direction >= 0 ? 1 : -1;
            var nextIndex = currentIndex + step;
            while (nextIndex >= 0 && nextIndex < siblingDirs.Count)
            {
                if (!IsExcludedSiblingDirectory(siblingDirs[nextIndex]) && DirectoryContainsImages(siblingDirs[nextIndex]))
                    return siblingDirs[nextIndex];
                nextIndex += step;
            }

            // When both Loop Back and Auto-Switch Sibling Directory are enabled,
            // wrap around across the sibling directory group (A -> B -> C -> A, and A -> C).
            if (Config.EnableLoopBackNavigation && siblingDirs.Count > 1)
            {
                nextIndex = step > 0 ? 0 : siblingDirs.Count - 1;
                while (nextIndex != currentIndex)
                {
                    if (!IsExcludedSiblingDirectory(siblingDirs[nextIndex]) && DirectoryContainsImages(siblingDirs[nextIndex]))
                        return siblingDirs[nextIndex];
                    nextIndex += step;
                }
            }
        }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }

        return null;
    }

    private static readonly HashSet<string> SystemRootFolderNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows",
        "Program Files",
        "Program Files (x86)",
        "ProgramData",
        "Recovery",
        "PerfLogs",
        "System Volume Information",
        "$Recycle.Bin",
    };

    private static string NormalizeDirPath(string path)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool IsProtectedSiblingBoundary(string currentDir, string parentDir)
    {
        try
        {
            var normCurrent = NormalizeDirPath(currentDir);
            var normParent = NormalizeDirPath(parentDir);

            // Block sideways jumps between top-level entries inside %USERPROFILE%
            // (Desktop, Downloads, Documents, Music, Pictures, Videos, OneDrive, etc.)
            var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(userProfile)
                && string.Equals(normParent, NormalizeDirPath(userProfile), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Also block jumping out of OneDrive-redirected or relocated Windows shell folders
            Environment.SpecialFolder[] specialRoots =
            [
                Environment.SpecialFolder.Desktop,
                Environment.SpecialFolder.DesktopDirectory,
                Environment.SpecialFolder.MyDocuments,
                Environment.SpecialFolder.MyPictures,
                Environment.SpecialFolder.MyMusic,
                Environment.SpecialFolder.MyVideos,
                Environment.SpecialFolder.Favorites,
            ];
            foreach (var special in specialRoots)
            {
                var specialPath = Environment.GetFolderPath(special);
                if (!string.IsNullOrEmpty(specialPath)
                    && string.Equals(normCurrent, NormalizeDirPath(specialPath), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }
        catch { }

        return false;
    }

    private static bool IsExcludedSiblingDirectory(string dirPath)
    {
        try
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(dirPath));
            if (string.IsNullOrEmpty(name) || name.StartsWith('.') || name.StartsWith('$'))
                return true;

            var attrs = File.GetAttributes(dirPath);
            if (attrs.HasFlag(FileAttributes.Hidden) || attrs.HasFlag(FileAttributes.System))
                return true;

            var parent = Directory.GetParent(Path.TrimEndingDirectorySeparator(dirPath));
            if (parent != null && parent.Parent == null && SystemRootFolderNames.Contains(name))
                return true;
        }
        catch (UnauthorizedAccessException) { return true; }
        catch (IOException) { return true; }

        return false;
    }


    /// <summary>
    /// Checks if a directory contains at least one supported image file.
    /// </summary>
    private static bool DirectoryContainsImages(string dirPath)
    {
        try
        {
            return Directory.EnumerateFiles(dirPath)
                .Any(f =>
                {
                    var ext = Path.GetExtension(f).ToLowerInvariant();
                    return ext.Length > 0 && Config.FileFormats.Contains(ext);
                });
        }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }


    /// <summary>
    /// Load the images list.
    /// </summary>
    /// <param name="inputPaths">The list of files to load</param>
    /// <param name="currentFilePath">The image file path to view first</param>
    public void LoadImageList(
        IEnumerable<string> inputPaths,
        string? currentFilePath)
    {
        if (!inputPaths.Any()) return;

        _inputFilePath = currentFilePath ??= string.Empty;

        var hasInitFile = !string.IsNullOrEmpty(currentFilePath);
        var dirPaths = new HashSet<string>();

        //  Get the distinct directories list
        #region Get the distinct directories list
        var isFirstPath = true;

        // parse string to absolute path
        var paths = inputPaths.Select(item => BHelper.ResolvePath(item));

        // prepare the distinct dir list
        var distinctDirsList = BHelper.GetDistinctDirsFromPaths(paths);

        foreach (var aPath in distinctDirsList)
        {
            var pathType = BHelper.CheckPath(aPath);
            if (pathType == PathType.Unknown) continue;

            var dirPath = aPath;

            // path is directory
            if (pathType == PathType.Dir)
            {
                // Issue #415: If the folder name ends in ALT+255 (alternate space),
                // DirectoryInfo strips it.
                if (!aPath.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    dirPath = aPath + Path.DirectorySeparatorChar;
                }
            }
            // path is file
            else
            {
                if (string.Equals(Path.GetExtension(aPath), ".lnk", StringComparison.OrdinalIgnoreCase))
                {
                    dirPath = FileShortcutApi.GetTargetPathFromShortcut(aPath);
                }
                else
                {
                    dirPath = Path.GetDirectoryName(aPath) ?? string.Empty;
                }
            }


            // TODO: Currently only have the ability to watch a single path for changes!
            if (isFirstPath)
            {
                isFirstPath = false;
                StartFileWatcher(dirPath);
            }

            // KBR 20181004 Fix observed bug: dropping multiple files from the same path
            // would load ALL files in said path multiple times! Prevent loading the same
            // path more than once.
            dirPaths.Add(dirPath);
        }
        #endregion // Get the distinct directories list


        Local.InitialInputPath = hasInitFile
            ? (distinctDirsList.Count > 0 ? distinctDirsList[0] : string.Empty)
            : currentFilePath;

        // initialize image list
        Local.InitImageList(null, distinctDirsList);
        if (!hasInitFile) Local.CurrentIndex = 0;


        // Load images to the list
        #region Load images to the list

        // update sort order setting
        _fileFinder.UseExplorerSortOrder = Config.ShouldUseExplorerSortOrder;

        // check if we should load images from foreground window
        var useForegroundWindow = Program.CanUseForegroundShell();

        // start finding image files
        _fileFinder.StartFindingFiles(
            useForegroundWindow ? Program.ForegroundShell : null,
            dirPaths,
            Config.EnableRecursiveLoading,
            Config.ShouldLoadHiddenImages,
            filePath =>
            {
                if (string.IsNullOrWhiteSpace(filePath)) return false;

                var ext = Path.GetExtension(filePath).ToLowerInvariant();
                return ext.Length > 0 && Config.FileFormats.Contains(ext);
            },
            filePaths => BHelper.SortFilePathList(filePaths,
                Config.ImageLoadingOrder,
                Config.ImageLoadingOrderType,
                Config.ShouldGroupImagesByDirectory));

        #endregion // Load images to the list

    }


    private void FileFinder_FilesEnumerated(object? sender, FilesEnumeratedEventArgs e)
    {
        // add to image list
        Local.Images.Add(e.FilePaths);

        _uiReporter.Report(new(new ImageListLoadedEventArgs()
        {
            InitFilePath = _inputFilePath,
        }, nameof(Local.RaiseImageListLoadedEvent)));
    }


    /// <summary>
    /// Updates <see cref="Local.CurrentIndex"/> according to the context.
    /// </summary>
    private static void UpdateCurrentIndex(string? currentFilePath)
    {
        if (string.IsNullOrEmpty(currentFilePath))
        {
            Local.CurrentIndex = -1;
            return;
        }

        // this part of code fixes calls on legacy 8.3 filenames
        // (for example opening files from IBM Notes)
        var di = new DirectoryInfo(currentFilePath);
        currentFilePath = di.FullName;


        // Find the index of current image
        Local.CurrentIndex = Local.Images.IndexOf(currentFilePath);


        // KBR 20181009
        // Changing "include subfolder" setting could lose the "current" image. Prefer
        // not to report said image is "corrupt", merely reset the index in that case.
        // 1. Setting: "include subfolders: ON".
        //    Open image in folder with images in subfolders.
        // 2. Move to an image in a subfolder.
        // 3. Change setting "include subfolders: OFF".
        // Issue: the image in the subfolder is attempted to be shown,
        // declared as corrupt/missing.
        // Issue #481: the test is incorrect when imagelist is empty (i.e. attempt to
        // open single, hidden image with 'show hidden' OFF)
        if (Local.CurrentIndex == -1
            && Local.Images.Length > 0
            && !Local.Images.ContainsDirPathOf(currentFilePath))
        {
            Local.CurrentIndex = 0;
        }
    }


    /// <summary>
    /// Clear and reload all thumbnails in gallery
    /// </summary>
    public void LoadGallery()
    {
        if (InvokeRequired)
        {
            Invoke(LoadGallery);
            return;
        }

        Gallery.SuspendLayout();
        using var memoryPhase = MemoryProbe.Begin("gallery.load-filenames");
        Gallery.Items.Clear();

        Gallery.Items.AddRange(Local.Images.FilePaths.ToArray());

        Gallery.ResumeLayout();
        UpdateGallerySize();

        SelectCurrentGalleryThumbnail();
        CaptureMemoryState();
    }

    private void CaptureMemoryState()
    {
        if (!MemoryProbe.Enabled || IsDisposed || Disposing) return;
        if (InvokeRequired)
        {
            if (IsHandleCreated) BeginInvoke(new Action(CaptureMemoryState));
            return;
        }
        MemoryProbe.Capture("ui.image-and-cache-state", new
        {
            filename = Local.Images.GetFilePath(Local.CurrentIndex),
            folderEntries = Local.Images.Length,
            fullImagesCached = Enumerable.Range(0, Local.Images.Length).Count(Local.Images.IsCached),
            neighbourPreloadCount = Config.NeighbourPreloadCount,
            galleryVisible = Gallery.Visible,
            gallery = Gallery.GetMemoryDiagnosticSnapshot(),
            PicMain.SourceWidth, PicMain.SourceHeight,
        });
    }


    /// <summary>
    /// Select current thumbnail
    /// </summary>
    public void SelectCurrentGalleryThumbnail()
    {
        if (InvokeRequired)
        {
            Invoke(new(SelectCurrentGalleryThumbnail));
            return;
        }

        if (Gallery.Items.Count > 0)
        {
            Gallery.ClearSelection();

            try
            {
                Gallery.Items[Local.CurrentIndex].Selected = true;
                Gallery.Items[Local.CurrentIndex].Focused = true;
                Gallery.ScrollToIndex(Local.CurrentIndex);
            }
            catch (ArgumentOutOfRangeException) { }
        }
    }


    /// <summary>
    /// View the next image using jump step.
    /// </summary>
    private async Task ViewNextAsync(int step,
        bool resetZoom = true,
        bool isSkipCache = false,
        int? frameIndex = null,
        string? filePath = null,
        CancellationTokenSource? tokenSrc = null)
    {
        Local.ImageTransform.Clear();

        if (Local.Images.Length == 0 && string.IsNullOrEmpty(filePath))
        {
            Local.CurrentIndex = -1;
            Local.Metadata = null;
            PicMain.SetImage(null);
            SetOwnedDisplayedPhoto(null);
            SetSessionPhotoPath(null);
            LoadImageInfo();
            return;
        }

        // temp index
        var shouldUpdateIndex = string.IsNullOrWhiteSpace(filePath);
        var imageIndex = shouldUpdateIndex ? Local.CurrentIndex + step : -1;
        var oldImgPath = Local.Images.GetFilePath(Local.CurrentIndex);


        try
        {
            // Validate image index
            #region Validate image index
            var oldIndex = Local.CurrentIndex;


            if (shouldUpdateIndex)
            {
                if (Local.Images.Length > 0)
                {
                    // Reach end of list
                    if (imageIndex >= Local.Images.Length || (Local.Images.Length == 1 && step > 0))
                    {
                        _uiReporter.Report(new(new ImageEventArgs()
                        {
                            Index = Local.CurrentIndex,
                            FilePath = oldImgPath,
                        }, nameof(Local.RaiseLastImageReachedEvent)));

                        if (Config.EnableAutoSwitchSiblingDir)
                        {
                            var nextDir = GetSiblingDirectory(1);
                            if (nextDir != null)
                            {
                                _pendingSwitchDirMessage = string.Format(
                                    Config.Language[$"{Name}._SwitchedToNextDirectory"],
                                    Path.GetFileName(nextDir));
                                PrepareLoading(nextDir, true);
                                return;
                            }
                        }

                        if (!Config.EnableLoopBackNavigation || Local.Images.Length == 1)
                        {
                            // if the image is not rendered yet
                            if (!PicMain.CanImageAnimate
                                && PicMain.ImageDrawingState != Viewer.ImageDrawingState.Done)
                            {
                                Local.CurrentIndex = Local.Images.Length - 1;
                                await ViewNextCancellableAsync(0, resetZoom, isSkipCache, frameIndex, filePath);
                            }
                            return;
                        }
                    }

                    // Reach the first image of list
                    if (imageIndex < 0 || (Local.Images.Length == 1 && step < 0))
                    {
                        _uiReporter.Report(new(new ImageEventArgs()
                        {
                            Index = Local.CurrentIndex,
                            FilePath = oldImgPath,
                        }, nameof(Local.RaiseFirstImageReachedEvent)));

                        if (Config.EnableAutoSwitchSiblingDir)
                        {
                            var prevDir = GetSiblingDirectory(-1);
                            if (prevDir != null)
                            {
                                _pendingSwitchDirMessage = string.Format(
                                    Config.Language[$"{Name}._SwitchedToPrevDirectory"],
                                    Path.GetFileName(prevDir));
                                _pendingNavigateToLast = true;
                                PrepareLoading(prevDir, true);
                                return;
                            }
                        }

                        if (!Config.EnableLoopBackNavigation || Local.Images.Length == 1)
                        {
                            // if the image is not rendered yet
                            if (!PicMain.CanImageAnimate
                                && PicMain.ImageDrawingState != Viewer.ImageDrawingState.Done)
                            {
                                Local.CurrentIndex = 0;
                                await ViewNextCancellableAsync(0, resetZoom, isSkipCache, frameIndex, filePath);
                            }
                            return;
                        }
                    }
                }


                // Check if current index is greater than upper limit
                if (imageIndex >= Local.Images.Length)
                    imageIndex = 0;

                // Check if current index is less than lower limit
                if (imageIndex < 0)
                    imageIndex = Local.Images.Length - 1;


                // Validate the snapshot entry even when its bitmap is already cached.
                imageIndex = ResolveExistingImageIndex(imageIndex, step < 0 ? -1 : 1);
                if (imageIndex < 0) return;
                // Update current index
                Local.CurrentIndex = imageIndex;
            }
            #endregion // Validate image index



            // check if loading is cancelled
            tokenSrc?.Token.ThrowIfCancellationRequested();
            IgPhoto? photo = null;

            var readSettings = new CodecReadOptions()
            {
                ColorProfileName = Config.ColorProfile,
                ApplyColorProfileForAll = Config.ShouldUseColorProfileForAll,
                AutoScaleDownLargeImage = false,
                UseEmbeddedThumbnailRawFormats = Config.UseEmbeddedThumbnailRawFormats,
                UseEmbeddedThumbnailOtherFormats = Config.UseEmbeddedThumbnailOtherFormats,
                EmbeddedThumbnailMinWidth = Config.EmbeddedThumbnailMinWidth,
                EmbeddedThumbnailMinHeight = Config.EmbeddedThumbnailMinHeight,
                MinDimensionToUseWIC = Config.MinDimensionToUseWIC,
                FrameIndex = frameIndex,
            };


            // load image metadata
            if (!string.IsNullOrEmpty(filePath))
            {
                photo?.Dispose();
                photo = new IgPhoto(filePath);
                readSettings.FirstFrameOnly = Config.SingleFrameFormats.Contains(photo.Extension);

                if (isSkipCache || Local.Metadata == null
                    || !Local.Metadata.FilePath.Equals(filePath, StringComparison.OrdinalIgnoreCase)
                    || Local.Metadata.FrameIndex != frameIndex)
                {
                    Local.Metadata = PhotoCodec.LoadMetadata(filePath, readSettings);
                }
            }
            else
            {
                Local.Metadata = Local.Images.GetMetadata(imageIndex, frameIndex);
            }



            // The foreground metadata is also the direct photo's decode metadata.
            if (photo != null) photo.Metadata = Local.Metadata;

            // image frame index
            Local.CurrentFrameIndex = Local.Metadata.FrameIndex;

            var imgFilePath = string.IsNullOrEmpty(filePath)
                ? Local.Images.GetFilePath(Local.CurrentIndex)
                : filePath;

            // check if we should use Webview2 viewer
            var useWebview2 = Config.UseWebview2ForSvg
                && imgFilePath.EndsWith(".svg", StringComparison.InvariantCultureIgnoreCase)
                && Web2.CheckWebview2Installed();


            // set busy state
            Local.IsBusy = true;

            _uiReporter.Report(new(new ImageLoadingEventArgs()
            {
                Index = Local.CurrentIndex,
                NewIndex = imageIndex,
                FilePath = imgFilePath,
                FrameIndex = Local.CurrentFrameIndex,
                IsViewingSeparateFrame = frameIndex != null,
                UseWebview2 = useWebview2,
            }, nameof(Local.RaiseImageLoadingEvent)));


            // check if loading is cancelled
            tokenSrc?.Token.ThrowIfCancellationRequested();

            // apply image list settings
            Local.Images.SingleFrameFormats = Config.SingleFrameFormats;
            Local.Images.ReadOptions = readSettings;


            // if we are using Webview2
            if (useWebview2)
            {
                photo?.Dispose();
                photo = new IgPhoto(imgFilePath)
                {
                    Metadata = Local.Metadata,
                };
            }
            else
            {

                // directly load the image file, skip image list
                if (photo != null)
                {
                    await photo.LoadAsync(readSettings, tokenSrc);

                    // update metadata for JXR format
                    if (Local.Metadata.FileExtension == ".JXR"
                        || Local.Metadata.FileExtension == ".HDP"
                        || Local.Metadata.FileExtension == ".WDP")
                    {
                        Local.Metadata = photo.Metadata;
                    }
                }
                else
                {
                    photo?.Dispose();
                    photo = await Local.Images.GetAsync(
                        imageIndex,
                        useCache: !isSkipCache,
                        tokenSrc: tokenSrc
                    );
                }
            }


            // check if loading is cancelled
            tokenSrc?.Token.ThrowIfCancellationRequested();


            if (shouldUpdateIndex && photo?.Error != null && IsMissingImageFile(imgFilePath))
                throw new FileNotFoundException("The snapshot entry disappeared.", imgFilePath);

            _uiReporter.Report(new(new ImageLoadedEventArgs()
            {
                Index = imageIndex,
                FrameIndex = Local.CurrentFrameIndex,
                IsViewingSeparateFrame = frameIndex != null,
                FilePath = imgFilePath,
                Data = photo,
                Error = photo?.Error,
                ResetZoom = resetZoom,
                UseWebview2 = useWebview2,
            }, nameof(Local.RaiseImageLoadedEvent)));


            // check if embedded video exists
            _ = photo.LoadEmbeddedVideoAsync(tokenSrc)
                .ContinueWith(task =>
                {
                    _uiReporter.Report(new(new EmbeddedVideoCheckedEventArgs()
                    {
                        Photo = photo,
                        LoadRequest = tokenSrc,
                    }));
                });
        }
        catch (Exception) when (shouldUpdateIndex && IsMissingImageFile(Local.Images.GetFilePath(imageIndex)))
        {
            // A file can disappear between validation and metadata/decode.
            var nextIndex = ResolveExistingImageIndex(imageIndex, step < 0 ? -1 : 1);
            if (nextIndex >= 0)
            {
                Local.CurrentIndex = nextIndex;
                await ViewNextAsync(0, resetZoom, isSkipCache, frameIndex, null, tokenSrc);
            }
        }
        catch (OperationCanceledException)
        {
            Local.Images.CancelLoading(imageIndex);
            // A canceled request doesn't own the displayed image. A later request or
            // explicit unload will exchange it on the UI thread.

            var imgFilePath = string.IsNullOrEmpty(filePath)
                ? Local.Images.GetFilePath(Local.CurrentIndex)
                : filePath;

            _uiReporter.Report(new(new ImageEventArgs()
            {
                Index = imageIndex,
                FilePath = imgFilePath,
            }, nameof(Local.RaiseImageUnloadedEvent)));
        }

        Local.IsBusy = false;

    }


    /// <summary>
    /// View the next image using jump step
    /// </summary>
    /// <param name="step">The step to change image index. Use <c>0</c> to reload the viewing image.</param>
    /// <param name="resetZoom"></param>
    /// <param name="isSkipCache"></param>
    /// <param name="frameIndex">Use <c>null</c> to load the default frame index.</param>
    /// <param name="filePath">Load this file and ignore the image list.</param>
    public async Task ViewNextCancellableAsync(int step,
        bool resetZoom = true,
        bool isSkipCache = false,
        int? frameIndex = null,
        string? filePath = null)
    {
        _loadCancelTokenSrc?.Cancel();
        _loadCancelTokenSrc?.Dispose();
        _loadCancelTokenSrc = new();

        await ViewNextAsync(step, resetZoom, isSkipCache, frameIndex, filePath, _loadCancelTokenSrc);
    }


    #endregion // Image Loading functions


    // UI reporter
    #region UI reporter

    private void ReportToUIThread(ProgressReporterEventArgs e)
    {
        // lazy load low priority form data
        if (e.Type.Equals(nameof(LoadLowPriorityFormData), StringComparison.OrdinalIgnoreCase))
        {
            LoadLowPriorityFormData();
            return;
        }


        // Image is being loaded
        if (e.Type.Equals(nameof(Local.RaiseImageLoadingEvent), StringComparison.OrdinalIgnoreCase)
            && e.Data is ImageLoadingEventArgs e1)
        {
            Local.RaiseImageLoadingEvent(e1);
            HandleImageProgress_Loading(e1);
            return;
        }

        // Image is loaded
        if (e.Type.Equals(nameof(Local.RaiseImageLoadedEvent), StringComparison.OrdinalIgnoreCase)
            && e.Data is ImageLoadedEventArgs e2)
        {
            Local.RaiseImageLoadedEvent(e2);
            _ = HandleImageProgress_LoadedAsync(e2);
            return;
        }

        // Image is unloaded
        if (e.Type.Equals(nameof(Local.RaiseImageUnloadedEvent), StringComparison.OrdinalIgnoreCase)
            && e.Data is ImageEventArgs e3)
        {
            Local.RaiseImageUnloadedEvent(e3);
            return;
        }

        // Embedded video is found
        if (e.Data is EmbeddedVideoCheckedEventArgs e4)
        {
            if (!ReferenceEquals(e4.LoadRequest, _loadCancelTokenSrc)
                || !string.Equals(e4.Photo.FilePath, _sessionPhotoPath, StringComparison.OrdinalIgnoreCase)) return;
            PicMain.ShowMotionButton = e4.Photo.EmbeddedVideo?.Length > 0;
            // A minimize during decode cannot capture a viewport. Retry after
            // the same photo is installed and its motion-photo check has finished.
            if (WindowState == FormWindowState.Minimized) TryOffloadMinimizedPhoto(imageJustLoaded: true);
            return;
        }

        // Image list is loaded
        if (e.Type.Equals(nameof(Local.RaiseImageListLoadedEvent), StringComparison.OrdinalIgnoreCase)
            && e.Data is ImageListLoadedEventArgs e5)
        {
            Local.RaiseImageListLoadedEvent(e5);
            HandleImageList_Loaded(e5);
            return;
        }

        // the first image is reached
        if (e.Type.Equals(nameof(Local.RaiseFirstImageReachedEvent), StringComparison.OrdinalIgnoreCase)
            && e.Data is ImageEventArgs e6)
        {
            Local.RaiseFirstImageReachedEvent(e6);
            HandleImage_FirstReached();
            return;
        }

        // the last image is reached
        if (e.Type.Equals(nameof(Local.RaiseLastImageReachedEvent), StringComparison.OrdinalIgnoreCase)
            && e.Data is ImageEventArgs e7)
        {
            Local.RaiseLastImageReachedEvent(e7);
            HandleImage_LastReached();
            return;
        }

        // image transform changed
        if (e.Type.Equals(nameof(ImageTransform_Changed), StringComparison.OrdinalIgnoreCase))
        {
            LoadImageInfo(ImageInfoUpdateTypes.Path | ImageInfoUpdateTypes.Name);
            return;
        }
    }


    private void HandleImageProgress_Loading(ImageLoadingEventArgs e)
    {
        SaveCurrentScrollPositionAndPauseTracking();
        _minimizedReloadCancellation?.Cancel();
        Local.IsImageError = false;

        PicMain.ShowMotionButton = false;
        PicMain.ClearMessage(false);
        if (e.Index >= 0 || !string.IsNullOrEmpty(e.FilePath))
        {
            PicMain.ShowMessage(Config.Language[$"{Name}._Loading"], null, delayMs: 1500);
        }

        // Select thumbnail item
        if (e.NewIndex >= 0)
        {
            _ = BHelper.RunAsThread(SelectCurrentGalleryThumbnail);
        }

        // show image preview if it's not cached
        if (!e.UseWebview2 && !Local.Images.IsCached(Local.CurrentIndex))
        {
            ShowImagePreview(e.FilePath, _loadCancelTokenSrc.Token);
        }

        _ = Task.Run(() => LoadImageInfo(null, e.FilePath));
    }


    private async Task HandleImageProgress_LoadedAsync(ImageLoadedEventArgs e)
    {
        var error = e.Error;

        // if image needs to display in Webview2 viweer
        if (e.UseWebview2)
        {
            PicMain.ClearMessage();

            try
            {
                await PicMain.SetImageWeb2Async(e.Data, _loadCancelTokenSrc.Token);
            }
            catch (Exception ex) { error = ex; }
        }


        // image error
        if (error != null)
        {
            Local.IsImageError = true;
            Local.ImageModifiedPath = string.Empty;

            IG_Unload();

            var emoji = BHelper.IsOS(WindowsOS.Win11OrLater) ? "🥲" : "🙄";
            var archInfo = Environment.Is64BitProcess ? "64-bit" : "32-bit";
            var appVersion = App.Version + $" ({archInfo}, .NET {Environment.Version})";

            var debugInfo = $"ImageGlass {Const.APP_CODE.CapitalizeFirst()} v{appVersion}" +
                $"\r\n{ImageMagick.MagickNET.Version}" +
                $"\r\n" +
                $"\r\nℹ️ Error details:" +
                $"\r\n";

            var errorLines = error.StackTrace?.Split("\r\n", StringSplitOptions.RemoveEmptyEntries).Take(2) ?? [];
            var errDetails = error.Message + "\r\n\r\n" + string.Join("\r\n", errorLines);

            PicMain.ShowMessage(debugInfo +
                error.Source + ": " + errDetails,
                Config.Language[$"{Name}.{nameof(PicMain)}._ErrorText"] + $" {emoji}");
        }

        // use native viewer to display image
        else if (!(e.Data?.ImgData.IsImageNull ?? true))
        {
            // delete clipboard image
            ClearClipboardImage();
            Local.TempImagePath = null;


            bool isNewImage;
            try
            {
                // Keep viewer zoom mode synchronized with the active window/session mode.
                if (PicMain.ZoomMode != SessionZoomMode)
                {
                    PicMain.ZoomMode = SessionZoomMode;
                }

                // set the main image
                isNewImage = e.ResetZoom || !string.Equals(_scrollPositionFilePath, e.FilePath, StringComparison.OrdinalIgnoreCase);
                PicMain.SetImage(e.Data.ImgData,
                    autoAnimate: !e.IsViewingSeparateFrame,
                    frameIndex: e.FrameIndex,
                    resetZoom: e.ResetZoom,
                    channels: Local.ImageChannels);
            }
            catch (Exception ex)
            {
                e.Error = ex;
                _ = HandleImageProgress_LoadedAsync(e);
                return;
            }

            // update window fit
            if (e.ResetZoom && Config.EnableWindowFit)
            {
                FitWindowToImage();
            }

            ApplyScrollPositionForLoadedImage(e.FilePath, isNewImage);

            PicMain.ClearMessage();
        }


        // A direct open (Index == -1) is not owned by the folder cache.
        // Release its predecessor only after SetImage has stopped using it.
        if (error == null && (e.UseWebview2 || !(e.Data?.ImgData.IsImageNull ?? true)))
        {
            SetOwnedDisplayedPhoto(e.Index < 0 ? e.Data : null);
            SetSessionPhotoPath(e.FilePath);
            UpdateActiveTabTitle(e.FilePath);
        }
        else if (error != null && e.Index < 0)
            e.Data?.Dispose();

        // select thumbnail
        if (e.Index >= 0)
        {
            SelectCurrentGalleryThumbnail();
        }


        LoadImageInfo(ImageInfoUpdateTypes.Dimension | ImageInfoUpdateTypes.FrameCount);


        if (_pendingSwitchDirMessage != null)
        {
            var switchDurationMs = Config.InAppMessageDuration > 0
                ? Config.InAppMessageDuration * 2
                : 0;
            PicMain.ShowMessage(_pendingSwitchDirMessage, switchDurationMs);
            _pendingSwitchDirMessage = null;
        }

        CaptureMemoryState();
        MemoryProbe.ScheduleSettledSnapshots(CaptureMemoryState);

    }


    private void HandleImageList_Loaded(ImageListLoadedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.InitFilePath))
        {
            UpdateCurrentIndex(e.InitFilePath);
        }

        if (_pendingNavigateToLast && Local.Images.Length > 0)
        {
            _pendingNavigateToLast = false;
            Local.CurrentIndex = Local.Images.Length - 1;
            _ = ViewNextCancellableAsync(0);
        }

        LoadImageInfo(ImageInfoUpdateTypes.ListCount);

        // start image caching, don't cache the current index
        var includeCurrentIndex = !Local.Images.IsCached(Local.CurrentIndex);
        Local.Images.StartCaching(Local.CurrentIndex, includeCurrentIndex);

        // Load thumnbnail
        BHelper.RunAsThread(LoadGallery);
    }


    private void HandleImage_FirstReached()
    {
        if (Config.EnableAutoSwitchSiblingDir) return;

        if (!Config.EnableLoopBackNavigation || Local.Images.Length == 1)
        {
            PicMain.ShowMessage(Config.Language[$"{Name}._ReachedFirstImage"],
                Config.InAppMessageDuration);
        }
    }


    private void HandleImage_LastReached()
    {
        if (Config.EnableAutoSwitchSiblingDir) return;

        if (!Config.EnableLoopBackNavigation || Local.Images.Length == 1)
        {
            PicMain.ShowMessage(Config.Language[$"{Name}._ReachedLastLast"],
                Config.InAppMessageDuration);
        }
    }


    private void ImageTransform_Changed(object? sender, EventArgs e)
    {
        _uiReporter.Report(new(e, nameof(ImageTransform_Changed)));
    }


    #endregion // UI reporter


    /// <summary>
    /// Show image preview using the thumbnail
    /// </summary>
    public void ShowImagePreview(string filePath, CancellationToken token = default)
    {
        if (InvokeRequired)
        {
            Invoke(ShowImagePreview, filePath, token);
            return;
        }

        if (Local.Metadata == null || !Config.ShowImagePreview) return;
        WicBitmapSource? wicSrc = null;
        IgImgData? previewData = null;
        try
        {


            try
            {
                token.ThrowIfCancellationRequested();

                var isImageBigForThumbnail = Local.Metadata.RenderedWidth >= 4000
                    || Local.Metadata.RenderedHeight >= 4000;

                // get embedded thumbnail for preview
                wicSrc = PhotoCodec.GetEmbeddedThumbnail(filePath,
                    rawThumbnail: true, exifThumbnail: isImageBigForThumbnail, token: token, metadata: Local.Metadata);

                // use thumbnail image for preview
                if (wicSrc == null && isImageBigForThumbnail)
                {
                    if (Local.CurrentIndex >= 0 && Local.CurrentIndex < Gallery.Items.Count)
                    {
                        token.ThrowIfCancellationRequested();
                        var thumbItem = Gallery.Items[Local.CurrentIndex];

                        if (thumbItem.ThumbnailImage is Image thumb
                            && thumbItem.FilePath.Equals(filePath, StringComparison.OrdinalIgnoreCase))
                        {
                            wicSrc?.Dispose();
                            wicSrc = BHelper.ToWicBitmapSource(thumb);
                        }
                    }
                }
            }
            catch (OperationCanceledException) { return; }
            catch { }


            if (wicSrc != null)
            {
                try
                {
                    Size previewSize;
                    token.ThrowIfCancellationRequested();

                    // get preview size
                    if (SessionZoomMode == ZoomMode.LockZoom && !PicMain.LockedViewportWidthRatio.HasValue)
                    {
                        previewSize = new((int)Local.Metadata.RenderedWidth, (int)Local.Metadata.RenderedHeight);
                    }
                    else
                    {
                        var zoomFactor = PicMain.CalculateZoomFactor(SessionZoomMode, Local.Metadata.RenderedWidth, Local.Metadata.RenderedHeight);

                        previewSize = new((int)(Local.Metadata.RenderedWidth * zoomFactor), (int)(Local.Metadata.RenderedHeight * zoomFactor));
                    }


                    // scale the preview image
                    if (wicSrc.Width < previewSize.Width || wicSrc.Height < previewSize.Height)
                    {
                        // sync interpolation mode for the preview
                        var interpolation = DirectN.WICBitmapInterpolationMode.WICBitmapInterpolationModeLinear;
                        if (PicMain.ZoomFactor > 1 &&
                            (PicMain.CurrentInterpolation == ImageInterpolation.HighQualityBicubic))
                        {
                            interpolation = DirectN.WICBitmapInterpolationMode.WICBitmapInterpolationModeNearestNeighbor;
                        }

                        token.ThrowIfCancellationRequested();
                        wicSrc.Scale(previewSize.Width, previewSize.Height, interpolation);
                    }

                    token.ThrowIfCancellationRequested();
                    previewData = new()
                    {
                        Image = wicSrc,
                        CanAnimate = false,
                        FrameCount = 1,
                    };
                    PicMain.SetImage(previewData, isForPreview: true, channels: Local.ImageChannels);
                    // The viewer now owns the preview until replacement/unload.
                    previewData = null;
                    wicSrc = null;
                }
                catch (OperationCanceledException) { }
            }
        }
        finally
        {
            if (previewData != null)
            {
                PicMain.DisposeImageResources();
                previewData.Dispose();
            }
            wicSrc?.Dispose();
        }
    }


    /// <summary>
    /// Loads image info in status bar
    /// </summary>
    public void LoadImageInfo(ImageInfoUpdateTypes? types = null, string? filename = null)
    {
        if (InvokeRequired)
        {
            Invoke(LoadImageInfo, types, filename);
            return;
        }

        var updateAll = ImageInfo.IsNull || types == null;
        var clipboardImageText = string.Empty;
        var isClipboardImage = Local.ClipboardImage != null && !Local.ClipboardImage.ComObject.IsDisposed;


        // AppName
        if (Config.ImageInfoTags.Contains(nameof(ImageInfo.AppName)))
        {
            ImageInfo.AppName = App.AppName;
        }
        else
        {
            ImageInfo.AppName = string.Empty;
        }

        // Zoom
        if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.Zoom))
        {
            if (Config.ImageInfoTags.Contains(nameof(ImageInfo.Zoom))
                && (Local.Images.Length > 0 || isClipboardImage))
            {
                ImageInfo.Zoom = $"{Math.Round(PicMain.ZoomFactor * 100, 2):n2}%";
            }
            else
            {
                ImageInfo.Zoom = string.Empty;
            }
        }


        // the viewing image is a clipboard image
        if (isClipboardImage)
        {
            clipboardImageText = Config.Language[$"{Name}._ClipboardImage"];

            // Dimension
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.Dimension))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.Dimension)))
                {
                    ImageInfo.Dimension = $"{Local.ClipboardImage.Width} x {Local.ClipboardImage.Height} px";
                }
                else
                {
                    ImageInfo.Dimension = string.Empty;
                }
            }
        }
        // the viewing image is from the image list
        else
        {
            var fullPath = string.IsNullOrEmpty(filename)
                ? Local.Images.GetFilePath(Local.CurrentIndex)
                : BHelper.ResolvePath(filename);

            // ListCount
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.ListCount))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.ListCount))
                    && Local.Images.Length > 0)
                {
                    using var listInfo = ZString.CreateStringBuilder();
                    listInfo.Append(Local.CurrentIndex + 1);
                    listInfo.Append('/');
                    listInfo.Append(Local.Images.Length);

                    ImageInfo.ListCount = ZString.Format(
                        Config.Language[$"_.{nameof(ImageInfo)}._{nameof(ImageInfo.ListCount)}"],
                        listInfo.ToString());
                }
                else
                {
                    ImageInfo.ListCount = string.Empty;
                }
            }

            // Name
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.Name))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.Name)))
                {
                    var askterisk = Local.ImageTransform.HasChanges ? "*" : string.Empty;
                    ImageInfo.Name = Path.GetFileName(fullPath) + askterisk;
                }
                else
                {
                    ImageInfo.Name = string.Empty;
                }
            }

            // Path
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.Path))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.Path)))
                {
                    var askterisk = Local.ImageTransform.HasChanges ? "*" : string.Empty;
                    ImageInfo.Path = fullPath + askterisk;
                }
                else
                {
                    ImageInfo.Path = string.Empty;
                }
            }

            // FileSize
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.FileSize))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.FileSize))
                    && Local.Metadata != null)
                {
                    ImageInfo.FileSize = Local.Metadata.FileSizeFormated;
                }
                else
                {
                    ImageInfo.FileSize = string.Empty;
                }
            }

            // FrameCount
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.FrameCount))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.FrameCount))
                    && Local.Metadata != null
                    && Local.Metadata.FrameCount > 1)
                {
                    using var frameInfo = ZString.CreateStringBuilder();
                    if (Local.Metadata != null)
                    {
                        frameInfo.Append(Local.Metadata.FrameIndex + 1);
                        frameInfo.Append('/');
                        frameInfo.Append(Local.Metadata.FrameCount);
                    }

                    ImageInfo.FrameCount = ZString.Format(
                        Config.Language[$"_.{nameof(ImageInfo)}._{nameof(ImageInfo.FrameCount)}"],
                        frameInfo.ToString());
                }
                else
                {
                    ImageInfo.FrameCount = string.Empty;
                }

                // update frame info on PageNav toolbar
                UpdateFrameNavToolbarButtonState();
            }

            // Dimension
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.Dimension))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.Dimension))
                    && Local.Metadata != null)
                {
                    ImageInfo.Dimension = $"{Local.Metadata.RenderedWidth:n0}×{Local.Metadata.RenderedHeight:n0}";

                    if (Local.Metadata.RenderedWidth != Local.Metadata.OriginalWidth
                        || Local.Metadata.RenderedHeight != Local.Metadata.OriginalHeight)
                    {
                        ImageInfo.Dimension += $"  ({Local.Metadata.OriginalWidth:n0}×{Local.Metadata.OriginalHeight:n0})";
                    }
                }
                else
                {
                    ImageInfo.Dimension = string.Empty;
                }
            }

            // ModifiedDateTime
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.ModifiedDateTime))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.ModifiedDateTime))
                    && Local.Metadata != null)
                {
                    ImageInfo.ModifiedDateTime = Local.Metadata.FileLastWriteTimeFormated + " (m)";
                }
                else
                {
                    ImageInfo.ModifiedDateTime = string.Empty;
                }
            }

            // ExifRating
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.ExifRating))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.ExifRating))
                    && Local.Metadata != null)
                {
                    ImageInfo.ExifRating = BHelper.FormatStarRatingText(Local.Metadata.ExifRatingPercent);
                }
                else
                {
                    ImageInfo.ExifRating = string.Empty;
                }
            }

            // ExifDateTime
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.ExifDateTime))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.ExifDateTime))
                    && Local.Metadata != null
                    && Local.Metadata.ExifDateTime != null)
                {
                    ImageInfo.ExifDateTime = BHelper.FormatDateTime(Local.Metadata.ExifDateTime) + " (e)";
                }
                else
                {
                    ImageInfo.ExifDateTime = string.Empty;
                }
            }

            // ExifDateTimeOriginal
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.ExifDateTimeOriginal))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.ExifDateTimeOriginal))
                    && Local.Metadata != null
                    && Local.Metadata.ExifDateTimeOriginal != null)
                {
                    ImageInfo.ExifDateTimeOriginal = BHelper.FormatDateTime(Local.Metadata.ExifDateTimeOriginal) + " (o)";
                }
                else
                {
                    ImageInfo.ExifDateTimeOriginal = string.Empty;
                }
            }

            // DateTimeAuto
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.DateTimeAuto))
            {
                var dtStr = string.Empty;

                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.DateTimeAuto))
                    && Local.Metadata != null)
                {
                    if (Local.Metadata.ExifDateTimeOriginal != null)
                    {
                        dtStr = BHelper.FormatDateTime(Local.Metadata.ExifDateTimeOriginal) + " (o)";
                    }
                    else if (Local.Metadata.ExifDateTime != null)
                    {
                        dtStr = BHelper.FormatDateTime(Local.Metadata.ExifDateTime) + " (e)";
                    }
                    else
                    {
                        dtStr = Local.Metadata.FileLastWriteTimeFormated + " (m)";
                    }
                }

                ImageInfo.DateTimeAuto = dtStr;
            }

            // ColorSpace
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.ColorSpace))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.ColorSpace))
                    && Local.Metadata != null
                    && !string.IsNullOrEmpty(Local.Metadata.ColorSpace))
                {
                    var colorProfile = !string.IsNullOrEmpty(Local.Metadata.ColorProfile)
                        ? Local.Metadata.ColorProfile
                        : "-";

                    if (Local.Metadata.ColorSpace.Equals(colorProfile, StringComparison.OrdinalIgnoreCase))
                    {
                        ImageInfo.ColorSpace = Local.Metadata.ColorSpace;
                    }
                    else
                    {
                        ImageInfo.ColorSpace = $"{Local.Metadata.ColorSpace}/{colorProfile}";
                    }
                }
                else
                {
                    ImageInfo.ColorSpace = string.Empty;
                }
            }

            // DPI
            if (updateAll || types!.Value.HasFlag(ImageInfoUpdateTypes.DPI))
            {
                if (Config.ImageInfoTags.Contains(nameof(ImageInfo.DPI))
                    && Local.Metadata != null
                    && Local.Metadata.DpiX > 0
                    && Local.Metadata.DpiY > 0)
                {
                    ImageInfo.DPI = $"{Local.Metadata.DpiX:n0}×{Local.Metadata.DpiY:n0} DPI";
                }
                else
                {
                    ImageInfo.DPI = string.Empty;
                }
            }
        }

        Text = ImageInfo.ToString(Config.ImageInfoTags, Local.ClipboardImage != null, clipboardImageText);
    }


    /// <summary>
    /// Executes user action
    /// </summary>
    public async Task ExecuteUserActionAsync(SingleAction? ac)
    {
        if (ac == null) return;
        if (string.IsNullOrEmpty(ac.Executable)) return;

        var langPath = $"_._UserAction";
        Exception? error = null;


        // Executable is name of main menu item
        #region Main menu item executable
        var mnu = MnuMain.FindMenuItem(ac.Executable);

        if (mnu != null) mnu.PerformClick();
        else if (ac.Executable.StartsWith("Mnu", StringComparison.Ordinal))
        {
            error = new MissingFieldException(ZString.Format(Config.Language[$"{langPath}._MenuNotFound"], ac.Executable));
        }
        #endregion


        // Executable is a predefined function in FrmMain.IGMethods
        #region IGMethods executable
        else if (ac.Executable.StartsWith("IG_", StringComparison.Ordinal))
        {
            // Find the private method in FrmMain
            if (GetType().GetMethod(ac.Executable) is MethodInfo method)
            {
                // check method's params
                var methodParams = method.GetParameters();
                var paramters = new List<object?>(methodParams.Length);


                for (var i = 0; i < methodParams.Length; i++)
                {
                    var mParam = methodParams[i];
                    var mParamValue = mParam.DefaultValue;
                    var type = Nullable.GetUnderlyingType(mParam.ParameterType) ?? mParam.ParameterType;

                    // get argument value
                    var argument = ac.Arguments.Skip(i).Take(1).FirstOrDefault();
                    if (argument is JsonElement) argument = argument.ToString();


                    if (type.IsPrimitive || type.Equals(typeof(string)))
                    {
                        if (string.IsNullOrEmpty(argument?.ToString()))
                        {
                            mParamValue = null;
                        }
                        else
                        {
                            try
                            {
                                mParamValue = Convert.ChangeType(argument, type);
                            }
                            catch (Exception ex) { error = ex; }
                        }
                    }
                    else
                    {
                        error = new MissingMethodException(
                            ZString.Format(Config.Language[$"{langPath}._MethodArgumentNotSupported"], ac.Executable), ac.Executable);
                    }


                    if (mParamValue != null && mParamValue.GetType().IsArray)
                    {
                        paramters.Add((object[])mParamValue);
                    }
                    else
                    {
                        paramters.Add(mParamValue);
                    }
                }


                // method must be bool/void()
                try
                {
                    method.Invoke(this, [.. paramters]);
                    error = null;
                }
                catch (Exception ex) { error = ex; }
            }
            else
            {
                error = new MissingMethodException(
                    ZString.Format(Config.Language[$"{langPath}._MethodNotFound"], ac.Executable));
            }
        }

        #endregion


        // Executable is a free path
        #region Free path executable
        else
        {
            var args = string.Join("", ac.Arguments) ?? string.Empty;
            var (Executable, Args) = BHelper.BuildExeArgs(ac.Executable, args, Local.Images.GetFilePath(Local.CurrentIndex));

            var result = await BHelper.RunExeCmd(Executable, Args, false, false);
            if (result != IgExitCode.Done)
            {
                error = new Win32Exception(ZString.Format(Config.Language[$"{langPath}._Win32ExeError"], ac.Executable));
            }
        }

        #endregion


        // run next action
        if (error == null)
        {
            await ExecuteUserActionAsync(ac.NextAction);
        }
        // show error if any
        else
        {
            Config.ShowError(this, error.ToString(), Config.Language["_._Error"], error.Message);
        }
    }


    /// <summary>
    /// Executes action from mouse event, returns the action executable.
    /// </summary>
    public string? ExecuteMouseAction(MouseClickEvent e)
    {
        if (Config.MouseClickActions.TryGetValue(e, out var toggleAction))
        {
            var isToggleOff = ToggleAction.IsToggleOff(toggleAction.Id);

            var action = toggleAction.ToggleOn;
            if (isToggleOff && toggleAction.ToggleOff != null)
            {
                action = toggleAction.ToggleOff;
            }

            var executable = action?.Executable.Trim();
            if (string.IsNullOrWhiteSpace(executable)) return null;


            if (e == MouseClickEvent.RightClick)
            {
                // update PicMain's context menu
                Local.UpdateFrmMain(UpdateRequests.MouseActions);

                if (executable is not (nameof(IG_OpenContextMenu))
                    and not (nameof(IG_OpenMainMenu)))
                {
                    _ = ExecuteUserActionAsync(action);
                }
            }
            else
            {
                _ = ExecuteUserActionAsync(action);
            }

            // update toggling value
            ToggleAction.SetToggleValue(toggleAction.Id, !isToggleOff);

            return executable;
        }

        return null;
    }



    #region Main Menu component

    /// <summary>
    /// Shows submenu items
    /// </summary>
    /// <param name="parentMenu"></param>
    private void ShowSubMenu(ToolStripMenuItem parentMenu)
    {
        MnuSubMenu.Items.Clear();

        foreach (ToolStripItem item in parentMenu.DropDownItems)
        {
            if (item.GetType() == typeof(ToolStripSeparator))
            {
                MnuSubMenu.Items.Add(new ToolStripSeparator());
            }
            else
            {
                MnuSubMenu.Items.Add(MenuUtils.Clone((ToolStripMenuItem)item));
            }
        }

        MnuSubMenu.Show(Cursor.Position);
    }


    private void MnuMain_Opening(object sender, System.ComponentModel.CancelEventArgs e)
    {
        try
        {

            MnuViewChannels.Enabled = true;
            MnuToggleImageAnimation.Enabled =
                MnuViewPreviousFrame.Enabled =
                MnuViewNextFrame.Enabled =
                MnuViewFirstFrame.Enabled =
                MnuViewLastFrame.Enabled = false;

            MnuSetLockScreen.Enabled = true;

            if (Local.Metadata?.FrameCount > 1)
            {
                MnuViewChannels.Enabled = false;

                MnuToggleImageAnimation.Enabled =
                    MnuViewPreviousFrame.Enabled =
                    MnuViewNextFrame.Enabled =
                    MnuViewFirstFrame.Enabled =
                    MnuViewLastFrame.Enabled = true;
            }


            // Get EditApp for editing
            UpdateEditAppInfoForMenu();
        }
        catch { }

    }


    private void MnuContext_Opening(object sender, System.ComponentModel.CancelEventArgs e)
    {
        // clear current items
        MnuContext.Items.Clear();

        var hasClipboardImage = Local.ClipboardImage != null;
        var imageNotFound = !File.Exists(Local.Images.GetFilePath(Local.CurrentIndex));


        // Open file at the very top (opens in new tab if an image is already loaded)
        MnuContext.Items.Add(MenuUtils.Clone(MnuOpenFile));
        MnuContext.Items.Add(new ToolStripSeparator());

        // View / Layout
        MnuContext.Items.Add(MenuUtils.Clone(MnuToggleToolbar));
        MnuContext.Items.Add(MenuUtils.Clone(MnuToggleTabBar));
        MnuContext.Items.Add(MenuUtils.Clone(MnuToggleTopMost));


        // File / Edit
        if (!imageNotFound)
        {
            MnuContext.Items.Add(new ToolStripSeparator());
            if (!hasClipboardImage)
            {
                MnuContext.Items.Add(MenuUtils.Clone(MnuLoadingOrders));
            }

            MnuContext.Items.Add(MenuUtils.Clone(MnuOpenWith));

            // menu Edit
            UpdateEditAppInfoForMenu();
            MnuContext.Items.Add(MenuUtils.Clone(MnuEdit));
        }


        // Clipboard
        MnuContext.Items.Add(new ToolStripSeparator());
        MnuContext.Items.Add(MenuUtils.Clone(MnuPasteImage));
        if (!imageNotFound || hasClipboardImage)
        {
            MnuContext.Items.Add(MenuUtils.Clone(MnuCopyImageData));
        }
        if (!imageNotFound && !hasClipboardImage)
        {
            MnuContext.Items.Add(MenuUtils.Clone(MnuCopyFile));
            MnuContext.Items.Add(MenuUtils.Clone(MnuCutFile));
        }


        // File operations (keep Undo available even after deleting the last image in a folder)
        if ((!imageNotFound && !hasClipboardImage) || HasUndoActions)
        {
            MnuContext.Items.Add(new ToolStripSeparator());
            if (!imageNotFound && !hasClipboardImage)
            {
                MnuContext.Items.Add(MenuUtils.Clone(MnuRename));
                MnuContext.Items.Add(MenuUtils.Clone(MnuMoveToRecycleBin));
            }
            MnuContext.Items.Add(MenuUtils.Clone(MnuUndo));
        }

        if (!imageNotFound && !hasClipboardImage)
        {
            MnuContext.Items.Add(new ToolStripSeparator());
            MnuContext.Items.Add(MenuUtils.Clone(MnuCopyPath));
            MnuContext.Items.Add(MenuUtils.Clone(MnuOpenLocation));
            MnuContext.Items.Add(MenuUtils.Clone(MnuImageProperties));
        }

        // App
        MnuContext.Items.Add(new ToolStripSeparator());
        MnuContext.Items.Add(MenuUtils.Clone(MnuSettings));
        MnuContext.Items.Add(MenuUtils.Clone(MnuExit));
    }



    // Menu File
    #region Menu File

    private void MnuOpenFile_Click(object sender, EventArgs e)
    {
        IG_OpenFile();
    }

    private void MnuNewWindow_Click(object sender, EventArgs e)
    {
        IG_NewWindow();
    }

    private void MnuSave_Click(object sender, EventArgs e)
    {
        IG_Save();
    }

    private void MnuSaveAs_Click(object sender, EventArgs e)
    {
        IG_SaveAs();
    }

    private void MnuOpenWith_Click(object sender, EventArgs e)
    {
        IG_OpenWith();
    }

    private void MnuEdit_Click(object sender, EventArgs e)
    {
        IG_OpenEditApp();
    }

    private void MnuPrint_Click(object sender, EventArgs e)
    {
        IG_Print();
    }

    private void MnuShare_Click(object sender, EventArgs e)
    {
        IG_Share();
    }

    private void MnuRefresh_Click(object sender, EventArgs e)
    {
        IG_Refresh();
    }

    private void MnuReload_Click(object sender, EventArgs e)
    {
        IG_Reload();
    }

    private void MnuReloadImageList_Click(object sender, EventArgs e)
    {
        IG_ReloadList();
    }

    private void MnuUnload_Click(object sender, EventArgs e)
    {
        IG_Unload();
    }

    #endregion // Menu File


    // Menu Navigation
    #region Menu Navigation
    private void MnuViewNext_Click(object sender, EventArgs e)
    {
        IG_ViewImage(1);
    }

    private void MnuViewPrevious_Click(object sender, EventArgs e)
    {
        IG_ViewImage(-1);
    }

    private void MnuGoTo_Click(object sender, EventArgs e)
    {
        IG_GoTo();
    }

    private void MnuGoToFirst_Click(object sender, EventArgs e)
    {
        IG_GoToFirst();
    }

    private void MnuGoToLast_Click(object sender, EventArgs e)
    {
        IG_GoToLast();
    }

    private void MnuViewNextFrame_Click(object sender, EventArgs e)
    {
        IG_ViewNextFrame();
    }

    private void MnuViewPreviousFrame_Click(object sender, EventArgs e)
    {
        IG_ViewPreviousFrame();
    }

    private void MnuViewFirstFrame_Click(object sender, EventArgs e)
    {
        IG_ViewFirstFrame();
    }

    private void MnuViewLastFrame_Click(object sender, EventArgs e)
    {
        IG_ViewLastFrame();
    }

    #endregion // Menu Navigation


    // Menu Zoom
    #region Menu Zoom
    private void MnuZoomIn_Click(object sender, EventArgs e)
    {
        IG_ZoomIn();
    }

    private void MnuZoomOut_Click(object sender, EventArgs e)
    {
        IG_ZoomOut();
    }

    private void MnuCustomZoom_Click(object sender, EventArgs e)
    {
        IG_CustomZoom();
    }

    private void MnuActualSize_Click(object sender, EventArgs e)
    {
        IG_SetZoom(1f);
    }

    private void MnuAutoZoom_Click(object sender, EventArgs e)
    {
        IG_SetZoomMode(nameof(ZoomMode.AutoZoom));
    }

    private void MnuLockZoom_Click(object sender, EventArgs e)
    {
        IG_SetZoomMode(nameof(ZoomMode.LockZoom));
    }

    private void MnuScaleToWidth_Click(object sender, EventArgs e)
    {
        IG_SetZoomMode(nameof(ZoomMode.ScaleToWidth));
    }

    private void MnuScaleToHeight_Click(object sender, EventArgs e)
    {
        IG_SetZoomMode(nameof(ZoomMode.ScaleToHeight));
    }

    private void MnuScaleToFit_Click(object sender, EventArgs e)
    {
        IG_SetZoomMode(nameof(ZoomMode.ScaleToFit));
    }

    private void MnuScaleToFill_Click(object sender, EventArgs e)
    {
        IG_SetZoomMode(nameof(ZoomMode.ScaleToFill));
    }



    #endregion // Menu Zoom


    // Menu Panning
    #region Panning

    private void MnuPanLeft_Click(object sender, EventArgs e)
    {
        IG_PanLeft();
    }

    private void MnuPanRight_Click(object sender, EventArgs e)
    {
        IG_PanRight();
    }

    private void MnuPanUp_Click(object sender, EventArgs e)
    {
        IG_PanUp();
    }

    private void MnuPanDown_Click(object sender, EventArgs e)
    {
        IG_PanDown();
    }

    private void MnuPanToLeftSide_Click(object sender, EventArgs e)
    {
        IG_PanToLeftSide();
    }

    private void MnuPanToRightSide_Click(object sender, EventArgs e)
    {
        IG_PanToRightSide();
    }

    private void MnuPanToTop_Click(object sender, EventArgs e)
    {
        IG_PanToTopSide();
    }

    private void MnuPanToBottom_Click(object sender, EventArgs e)
    {
        IG_PanToBottomSide();
    }

    private void MnuScrollPositionMode_Click(object sender, EventArgs e)
    {
        IG_CycleScrollPositionMode();
    }

    #endregion // Menu Panning


    // Menu Layout
    #region Menu Layout
    private void MnuToggleToolbar_Click(object sender, EventArgs e)
    {
        IG_ToggleToolbar();
    }

    private void MnuToggleTabBar_Click(object sender, EventArgs e)
    {
        IG_ToggleTabBar();
    }

    private void MnuNewTab_Click(object sender, EventArgs e)
    {
        IG_NewTab();
    }

    private void MnuCloseTab_Click(object sender, EventArgs e)
    {
        IG_CloseTab();
    }

    private void MnuNextTab_Click(object sender, EventArgs e)
    {
        IG_NextTab();
    }

    private void MnuPrevTab_Click(object sender, EventArgs e)
    {
        IG_PrevTab();
    }

    private void MnuReopenClosedTab_Click(object sender, EventArgs e)
    {
        IG_ReopenClosedTab();
    }

    private void MnuToggleGallery_Click(object sender, EventArgs e)
    {
        IG_ToggleGallery();
    }

    private void MnuToggleCheckerboard_Click(object sender, EventArgs e)
    {
        IG_ToggleCheckerboard();
    }

    private void MnuToggleTopMost_Click(object sender, EventArgs e)
    {
        IG_ToggleTopMost();
    }

    private void MnuChangeBackgroundColor_Click(object sender, EventArgs e)
    {
        IG_SetBackgroundColor();
    }
    #endregion // Menu Layout


    // Menu Image
    #region Menu Image

    private void MnuViewChannelRed_Click(object sender, EventArgs e)
    {
        if (MnuViewChannelRed.Checked)
        {
            Local.ImageChannels ^= ColorChannels.R;
        }
        else
        {
            Local.ImageChannels |= ColorChannels.R;
        }

        IG_SetImageColorChannels();
    }

    private void MnuViewChannelGreen_Click(object sender, EventArgs e)
    {
        if (MnuViewChannelGreen.Checked)
        {
            Local.ImageChannels ^= ColorChannels.G;
        }
        else
        {
            Local.ImageChannels |= ColorChannels.G;
        }

        IG_SetImageColorChannels();
    }

    private void MnuViewChannelBlue_Click(object sender, EventArgs e)
    {
        if (MnuViewChannelBlue.Checked)
        {
            Local.ImageChannels ^= ColorChannels.B;
        }
        else
        {
            Local.ImageChannels |= ColorChannels.B;
        }

        IG_SetImageColorChannels();
    }

    private void MnuViewChannelAlpha_Click(object sender, EventArgs e)
    {
        if (MnuViewChannelAlpha.Checked)
        {
            Local.ImageChannels ^= ColorChannels.A;
        }
        else
        {
            Local.ImageChannels |= ColorChannels.A;
        }

        IG_SetImageColorChannels();
    }

    private void MnuViewChannelRGBA_Click(object sender, EventArgs e)
    {
        Local.ImageChannels = ColorChannels.RGBA;
        IG_SetImageColorChannels();
    }

    private void MnuViewChannelRGB_Click(object sender, EventArgs e)
    {
        Local.ImageChannels = ColorChannels.RGB;
        IG_SetImageColorChannels();
    }

    private void MnuViewChannelRedAlpha_Click(object sender, EventArgs e)
    {
        Local.ImageChannels = ColorChannels.R | ColorChannels.A;
        IG_SetImageColorChannels();
    }

    private void MnuViewChannelGreenAlpha_Click(object sender, EventArgs e)
    {
        Local.ImageChannels = ColorChannels.G | ColorChannels.A;
        IG_SetImageColorChannels();
    }

    private void MnuViewChannelBlueAlpha_Click(object sender, EventArgs e)
    {
        Local.ImageChannels = ColorChannels.B | ColorChannels.A;
        IG_SetImageColorChannels();
    }

    private void MnuViewChannelAlphaOnly_Click(object sender, EventArgs e)
    {
        Local.ImageChannels = ColorChannels.A;
        IG_SetImageColorChannels();
    }

    private void MnuInvertColors_Click(object sender, EventArgs e)
    {
        IG_InvertColors();
    }


    private void MnuRotateLeft_Click(object sender, EventArgs e)
    {
        IG_Rotate(RotateOption.Left);
    }

    private void MnuRotateRight_Click(object sender, EventArgs e)
    {
        IG_Rotate(RotateOption.Right);
    }

    private void MnuFlipHorizontal_Click(object sender, EventArgs e)
    {
        IG_FlipImage(FlipOptions.Horizontal);
    }

    private void MnuFlipVertical_Click(object sender, EventArgs e)
    {
        IG_FlipImage(FlipOptions.Vertical);
    }

    private void MnuRename_Click(object sender, EventArgs e)
    {
        IG_Rename();
    }

    private void MnuMoveToRecycleBin_Click(object sender, EventArgs e)
    {
        IG_Delete(true);
    }

    private void MnuDeleteFromHardDisk_Click(object sender, EventArgs e)
    {
        IG_Delete(false);
    }

    private void MnuUndo_Click(object sender, EventArgs e)
    {
        IG_Undo();
    }

    private void MnuToggleImageAnimation_Click(object sender, EventArgs e)
    {
        IG_ToggleImageAnimation();
    }

    private void MnuExportFrames_Click(object sender, EventArgs e)
    {
        IG_ExportImageFrames();
    }

    private void MnuSetDesktopBackground_Click(object sender, EventArgs e)
    {
        IG_SetDesktopBackground();
    }

    private void MnuSetLockScreen_Click(object sender, EventArgs e)
    {
        IG_SetLockScreenBackground();
    }

    private void MnuOpenLocation_Click(object sender, EventArgs e)
    {
        IG_OpenLocation();
    }

    private void MnuImageProperties_Click(object sender, EventArgs e)
    {
        IG_OpenProperties();
    }


    #endregion // Menu Image


    // Window modes menu
    #region Window modes menu
    private void MnuWindowFit_Click(object sender, EventArgs e)
    {
        IG_ToggleWindowFit();
    }

    private void MnuFrameless_Click(object sender, EventArgs e)
    {
        IG_ToggleFrameless();
    }

    private void MnuFullScreen_Click(object sender, EventArgs e)
    {
        IG_ToggleFullScreen();
    }

    private void MnuSlideshow_Click(object sender, EventArgs e)
    {
        IG_ToggleSlideshow();
    }
    #endregion // Window modes menu


    // Menu Clipboard
    #region Menu Clipboard

    private void MnuPasteImage_Click(object sender, EventArgs e)
    {
        IG_PasteImage();
    }

    private void MnuCopyImageData_Click(object sender, EventArgs e)
    {
        IG_CopyImageData();
    }

    private void MnuCopyFile_Click(object sender, EventArgs e)
    {
        IG_CopyFiles();
    }

    private void MnuCutFile_Click(object sender, EventArgs e)
    {
        IG_CutFiles();
    }

    private void MnuCopyPath_Click(object sender, EventArgs e)
    {
        IG_CopyImagePath();
    }

    private void MnuClearClipboard_Click(object sender, EventArgs e)
    {
        IG_ClearClipboard();
    }


    #endregion // Menu Clipboard


    // Menu Tools
    #region Menu Tools

    private void MnuColorPicker_Click(object sender, EventArgs e)
    {
        IG_ToggleColorPicker();
    }

    private void MnuCropTool_Click(object sender, EventArgs e)
    {
        IG_ToggleCropTool();
    }

    private void MnuResizeTool_Click(object sender, EventArgs e)
    {
        IG_OpenResizeTool();
    }

    private void MnuFrameNav_Click(object sender, EventArgs e)
    {
        IG_ToggleFrameNavTool();
    }

    private void MnuLosslessCompression_Click(object sender, EventArgs e)
    {
        IG_LosslessCompression();
    }

    private void MnuGetMoreTools_Click(object sender, EventArgs e)
    {
        _ = BHelper.OpenUrlAsync("https://imageglass.org/tools", "from_get_more_tools");
    }


    #endregion // Menu Tools


    // Menu Help
    #region Menu Help
    private void MnuAbout_Click(object sender, EventArgs e)
    {
        IG_About();
    }



    private void MnuReportIssue_Click(object sender, EventArgs e)
    {
        IG_ReportIssue();
    }

    private void MnuQuickSetup_Click(object sender, EventArgs e)
    {
        IG_OpenQuickSetupDialog();
    }

    private void MnuSetDefaultPhotoViewer_Click(object sender, EventArgs e)
    {
        IG_SetDefaultPhotoViewer();
    }

    private void MnuRemoveDefaultPhotoViewer_Click(object sender, EventArgs e)
    {
        IG_RemoveDefaultPhotoViewer();
    }

    #endregion // Menu Help


    // Others
    #region Other menu
    private void MnuSettings_Click(object sender, EventArgs e)
    {
        IG_OpenSettings();
    }

    private void MnuExit_Click(object sender, EventArgs e)
    {
        IG_Exit();
    }


    #endregion // Other menu

    #endregion // Main Menu component



}
