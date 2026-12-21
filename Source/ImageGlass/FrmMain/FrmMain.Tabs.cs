// ImageCrystal custom additions, GPL-3.0-or-later.
using ImageGlass.Base;
using ImageGlass.Base.PhotoBox;
using ImageGlass.Settings;
using ImageGlass.UI;
using ImageGlass.Viewer;

namespace ImageGlass;

public partial class FrmMain
{
    private const int MaxClosedTabs = 25;

    public readonly ModernTabBar TabBar = new();

    private readonly List<TabSession> _tabs = [];
    private readonly Stack<ClosedTabEntry> _closedTabs = new();
    private int _activeTabIndex = -1;
    private TabSession? _pendingTabRestore;
    private bool _showTabBarBeforeFullscreen = true;

    // Auto-hide overlay peek state (active only when >= 2 tabs and !Config.ShowTabBar)
    private System.Windows.Forms.Timer? _tabBarPeekTimer;
    private bool _tabBarOverlayPeeking;
    private int _tabBarLeaveTicks;

    private sealed class TabSession
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string Title { get; set; } = string.Empty;
        public string? CurrentFilePath { get; set; }
        public string InitialInputPath { get; set; } = string.Empty;
        public List<string> FilePaths { get; set; } = [];
        public List<string> DistinctDirs { get; set; } = [];
        public int CurrentIndex { get; set; } = -1;
        public uint CurrentFrameIndex { get; set; }

        public ZoomMode ZoomMode { get; set; } = Config.ZoomMode;
        public float? LockedViewportWidthRatio { get; set; }
        public float ZoomFactor { get; set; } = 1f;
        public bool IsManualZoom { get; set; }
        public float RememberedScrollX { get; set; } = 0.5f;
        public float RememberedScrollY { get; set; } = 0.5f;
        public PointF? ExactScrollPosition { get; set; }
        public ColorChannels ImageChannels { get; set; } = ColorChannels.RGBA;

        public LinkedList<UndoableFileAction> UndoHistory { get; set; } = new();
    }

    private sealed record ClosedTabEntry(TabSession Snapshot, int ClosedAtIndex);

    public int TabCount => _tabs.Count;
    public int ActiveTabIndex => _activeTabIndex;
    public bool IsTabBarShown { get; private set; }
    internal bool HasClosedTabs => _closedTabs.Count > 0;
    internal bool IsTabBarPeeking => _tabBarOverlayPeeking;

    private void InitializeTabs()
    {
        TabBar.Name = nameof(TabBar);
        TabBar.Visible = false;
        TabBar.Dock = DockStyle.None;

        TabBar.TabSelected += (_, e) => SwitchToTab(e.Index);
        TabBar.TabCloseRequested += (_, e) => IG_CloseTab(e.Index);
        TabBar.TabMoved += (_, e) => MoveTab(e.OldIndex, e.NewIndex, syncTabBar: false);
        TabBar.NewTabRequested += (_, _) => IG_NewTab();
        TabBar.FilesDropped += (_, e) => OpenFilesInNewTabs(e.FilePaths);

        Controls.Add(TabBar);

        _tabBarPeekTimer = new System.Windows.Forms.Timer { Interval = 60 };
        _tabBarPeekTimer.Tick += TabBarPeekTimer_Tick;

        PicMain.MouseDown += PicMain_MouseDownForTabPeek;
        Resize += (_, _) =>
        {
            if (_tabBarOverlayPeeking)
            {
                PositionTabBarOverlay();
            }
        };
        Disposed += (_, _) =>
        {
            _tabBarPeekTimer?.Stop();
            _tabBarPeekTimer?.Dispose();
            _tabBarPeekTimer = null;
        };

        // Always start with one active tab
        _tabs.Add(new TabSession
        {
            Title = GetDefaultNewTabTitle(),
            ZoomMode = Config.ZoomMode,
        });
        _activeTabIndex = 0;
        RefreshTabBarItems();
    }

    private string GetDefaultNewTabTitle()
    {
        return Config.Language.TryGetValue($"{Name}.TabBar._NewTab", out var title) && !string.IsNullOrWhiteSpace(title)
            ? title
            : "New tab";
    }

    private string FormatTabTitle(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return GetDefaultNewTabTitle();
        var name = Path.GetFileName(filePath);
        return string.IsNullOrWhiteSpace(name) ? filePath : name;
    }

    private string? ResolveActiveTabFilePath()
    {
        if (Local.CurrentIndex >= 0 && Local.CurrentIndex < Local.Images.Length)
        {
            var path = Local.Images.GetFilePath(Local.CurrentIndex);
            if (!string.IsNullOrEmpty(path)) return path;
        }
        return _scrollPositionFilePath;
    }

    private void UpdateActiveTabTitle(string? filePath)
    {
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count) return;

        var tab = _tabs[_activeTabIndex];
        tab.CurrentFilePath = string.IsNullOrWhiteSpace(filePath) ? null : filePath;
        tab.Title = FormatTabTitle(tab.CurrentFilePath);
        RefreshTabBarItems();
    }

    private void RefreshTabBarItems()
    {
        var items = _tabs.Select(t => new ModernTabItem(
            t.Id,
            string.IsNullOrWhiteSpace(t.Title) ? GetDefaultNewTabTitle() : t.Title,
            t.CurrentFilePath ?? string.Empty));
        TabBar.SetTabs(items, _activeTabIndex);
    }

    private (DockStyle Dock, int Order) GetConfiguredTabBarLayout()
    {
        var dock = DockStyle.Top;
        var order = 1;

        if (Config.Layout.TryGetValue(TabBar.Name, out var layoutStr) && !string.IsNullOrWhiteSpace(layoutStr))
        {
            var parts = layoutStr.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length > 0)
            {
                var parsed = BHelper.ConvertType<DockStyle>(parts[0], DockStyle.Top);
                if (parsed is DockStyle.Top or DockStyle.Bottom) dock = parsed;
            }
            if (parts.Length > 1)
            {
                _ = int.TryParse(parts[1], out order);
            }
        }

        return (dock, order);
    }

    private bool ShouldPinTabBar => _tabs.Count >= 2 && Config.ShowTabBar;

    private bool ShouldAutoHideTabBar => _tabs.Count >= 2 && !Config.ShowTabBar;

    private void UpdateTabBarLayoutAndVisibility(bool performLayout = true)
    {
        if (MnuToggleTabBar != null)
        {
            MnuToggleTabBar.Checked = Config.ShowTabBar;
        }

        // Rule: Never appear when fewer than 2 tabs are open, regardless of ShowTabBar setting.
        if (_tabs.Count < 2)
        {
            _tabBarPeekTimer?.Stop();
            _tabBarOverlayPeeking = false;
            _tabBarLeaveTicks = 0;
            TabBar.IsOverlayMode = false;
            TabBar.Dock = DockStyle.None;
            TabBar.Visible = false;
            IsTabBarShown = false;
            if (performLayout) PerformLayout();
            return;
        }

        if (Config.ShowTabBar)
        {
            _tabBarPeekTimer?.Stop();
            _tabBarOverlayPeeking = false;
            _tabBarLeaveTicks = 0;
            TabBar.IsOverlayMode = false;
            TabBar.Visible = true;
            IsTabBarShown = true;
            LoadAppLayout(performLayout);
        }
        else
        {
            TabBar.Dock = DockStyle.None;
            TabBar.IsOverlayMode = true;
            if (!_tabBarOverlayPeeking)
            {
                TabBar.Visible = false;
                IsTabBarShown = false;
            }
            else
            {
                PositionTabBarOverlay();
                IsTabBarShown = true;
            }
            if (performLayout) LoadAppLayout(true);
            _tabBarPeekTimer?.Start();
        }
    }

    private (Rectangle Hotspot, Rectangle Overlay) GetTabBarPeekRegions()
    {
        var (dock, order) = GetConfiguredTabBarLayout();
        var w = Math.Max(0, ClientSize.Width);
        var h = Math.Max(0, ClientSize.Height);
        var barH = TabBar.Height;

        if (dock == DockStyle.Bottom)
        {
            var isOuterEdge = order == 0 || (!Gallery.Visible && !ToolbarContext.Visible);
            var bottomAnchor = isOuterEdge ? h : Math.Clamp(PicMain.Bottom, barH, h);
            var overlayY = Math.Max(0, bottomAnchor - barH);
            var rect = new Rectangle(0, overlayY, w, barH);
            return (rect, rect);
        }
        else
        {
            var isOuterEdge = order == 0 || !Toolbar.Visible;
            var topAnchor = isOuterEdge ? 0 : Math.Clamp(PicMain.Top, 0, Math.Max(0, h - barH));
            var rect = new Rectangle(0, topAnchor, w, barH);
            return (rect, rect);
        }
    }

    private void PositionTabBarOverlay()
    {
        var (_, overlay) = GetTabBarPeekRegions();
        TabBar.Bounds = overlay;
        TabBar.BringToFront();
    }

    private void ShowTabBarOverlay()
    {
        if (!ShouldAutoHideTabBar) return;
        _tabBarLeaveTicks = 0;
        if (_tabBarOverlayPeeking && TabBar.Visible)
        {
            PositionTabBarOverlay();
            return;
        }

        _tabBarOverlayPeeking = true;
        TabBar.IsOverlayMode = true;
        TabBar.Dock = DockStyle.None;
        PositionTabBarOverlay();
        TabBar.Visible = true;
        IsTabBarShown = true;
        TabBar.BringToFront();
    }

    private void HideTabBarOverlay()
    {
        if (!_tabBarOverlayPeeking) return;
        _tabBarOverlayPeeking = false;
        _tabBarLeaveTicks = 0;
        TabBar.Visible = false;
        IsTabBarShown = false;
    }

    private void TabBarPeekTimer_Tick(object? sender, EventArgs e)
    {
        if (!ShouldAutoHideTabBar || !Visible || WindowState == FormWindowState.Minimized)
        {
            HideTabBarOverlay();
            return;
        }

        var clientPt = PointToClient(Cursor.Position);
        var (hotspot, _) = GetTabBarPeekRegions();

        if (!_tabBarOverlayPeeking)
        {
            if (Form.ActiveForm == this && hotspot.Contains(clientPt))
            {
                ShowTabBarOverlay();
            }
            return;
        }

        if (TabBar.IsDraggingOrTouching || TabBar.Bounds.Contains(clientPt) || hotspot.Contains(clientPt))
        {
            _tabBarLeaveTicks = 0;
            return;
        }

        _tabBarLeaveTicks++;
        if (_tabBarLeaveTicks >= 4)
        {
            HideTabBarOverlay();
        }
    }

    private void PicMain_MouseDownForTabPeek(object? sender, MouseEventArgs e)
    {
        if (!ShouldAutoHideTabBar) return;

        var ptInForm = PointToClient(PicMain.PointToScreen(e.Location));
        var (hotspot, _) = GetTabBarPeekRegions();

        if (hotspot.Contains(ptInForm))
        {
            ShowTabBarOverlay();
        }
        else if (_tabBarOverlayPeeking && !TabBar.Bounds.Contains(ptInForm))
        {
            HideTabBarOverlay();
        }
    }

    private void SaveActiveTabState()
    {
        if (_activeTabIndex < 0 || _activeTabIndex >= _tabs.Count) return;

        SaveCurrentScrollPosition();

        var tab = _tabs[_activeTabIndex];
        tab.FilePaths = [.. Local.Images.FilePaths];
        tab.DistinctDirs = [.. Local.Images.DistinctDirs];
        tab.CurrentIndex = Local.CurrentIndex;
        tab.CurrentFrameIndex = Local.CurrentFrameIndex;
        var resolvedPath = ResolveActiveTabFilePath();
        if (!string.IsNullOrEmpty(resolvedPath))
        {
            tab.CurrentFilePath = resolvedPath;
        }
        tab.InitialInputPath = Local.InitialInputPath;
        tab.Title = FormatTabTitle(tab.CurrentFilePath);

        tab.ZoomMode = SessionZoomMode;
        tab.LockedViewportWidthRatio = PicMain.LockedViewportWidthRatio;
        tab.ZoomFactor = PicMain.ZoomFactor;
        tab.IsManualZoom = PicMain.IsManualZoom;

        var (rx, ry) = ExportRememberedScrollRatio();
        tab.RememberedScrollX = rx;
        tab.RememberedScrollY = ry;
        tab.ExactScrollPosition = PicMain.Source != ImageSource.Null && !PicMain.IsImageOffloaded
            ? PicMain.GetScrollPosition()
            : null;
        tab.ImageChannels = Local.ImageChannels;

        tab.UndoHistory = ExportUndoHistory();
    }

    private void RestoreTabState(TabSession tab)
    {
        _loadCancelTokenSrc?.Cancel();
        SaveCurrentScrollPositionAndPauseTracking();

        ImportUndoHistory(tab.UndoHistory);
        ImportRememberedScrollRatio(tab.RememberedScrollX, tab.RememberedScrollY);

        SessionZoomMode = tab.ZoomMode;
        PicMain.UseSmartLockZoom = Config.EnableSmartLockZoom;
        PicMain.ZoomMode = tab.ZoomMode;
        // Restore tab's Smart Lock Zoom ratio AFTER setting ZoomMode so LockZoom setter does not overwrite it
        PicMain.LockedViewportWidthRatio = tab.LockedViewportWidthRatio;
        SyncZoomModeMenuChecks(tab.ZoomMode);

        Local.ImageChannels = tab.ImageChannels;
        Local.InitialInputPath = tab.InitialInputPath;

        _pendingTabRestore = tab;

        Local.InitImageList(tab.FilePaths, [.. tab.DistinctDirs]);
        if (tab.DistinctDirs.Count > 0)
        {
            StartFileWatcher(tab.DistinctDirs[0]);
        }
        else
        {
            DisposeFileWatcher();
        }

        if (Local.Images.Length > 0)
        {
            var idx = tab.CurrentIndex;
            if (idx < 0 || idx >= Local.Images.Length)
            {
                idx = !string.IsNullOrEmpty(tab.CurrentFilePath)
                    ? Local.Images.IndexOf(tab.CurrentFilePath)
                    : 0;
                if (idx < 0) idx = 0;
            }
            Local.CurrentIndex = idx;
            Local.CurrentFrameIndex = tab.CurrentFrameIndex;

            BHelper.RunAsThread(LoadGallery);
            _ = ViewNextCancellableAsync(0,
                frameIndex: tab.CurrentFrameIndex > 0 ? (int)tab.CurrentFrameIndex : null);
        }
        else if (!string.IsNullOrEmpty(tab.CurrentFilePath) && File.Exists(tab.CurrentFilePath))
        {
            PrepareLoading(tab.CurrentFilePath, true);
        }
        else
        {
            _pendingTabRestore = null;
            Local.CurrentIndex = -1;
            Local.Metadata = null;
            PicMain.SetImage(null);
            SetOwnedDisplayedPhoto(null);
            SetSessionPhotoPath(null);
            _scrollPositionFilePath = null;
            Gallery.Items.Clear();
            LoadImageInfo();
        }

        UpdateToolbarItemsState();
    }

    private bool TryApplyPendingTabRestore(string? filePath)
    {
        var restore = _pendingTabRestore;
        if (restore == null) return false;
        _pendingTabRestore = null;

        _scrollPositionTrackingActive = false;
        _scrollPositionFilePath = filePath;

        if (PicMain == null || PicMain.Source == ImageSource.Null || PicMain.IsImageOffloaded)
            return true;

        if (restore.IsManualZoom && restore.ZoomFactor > 0f)
        {
            PicMain.SetZoomFactor(restore.ZoomFactor, isManualZoom: true);
        }
        if (restore.ExactScrollPosition is { } pos)
        {
            PicMain.SetScrollPosition(pos.X, pos.Y);
        }

        _scrollPositionTrackingActive = true;
        return true;
    }

    private void SyncZoomModeMenuChecks(ZoomMode zoomMode)
    {
        MnuAutoZoom.Checked = zoomMode == ZoomMode.AutoZoom;
        MnuLockZoom.Checked = zoomMode == ZoomMode.LockZoom;
        MnuScaleToWidth.Checked = zoomMode == ZoomMode.ScaleToWidth;
        MnuScaleToHeight.Checked = zoomMode == ZoomMode.ScaleToHeight;
        MnuScaleToFill.Checked = zoomMode == ZoomMode.ScaleToFill;
        MnuScaleToFit.Checked = zoomMode == ZoomMode.ScaleToFit;
    }

    public void SwitchToTab(int index)
    {
        if (index < 0 || index >= _tabs.Count || index == _activeTabIndex) return;

        SaveActiveTabState();
        _activeTabIndex = index;
        RestoreTabState(_tabs[_activeTabIndex]);
        RefreshTabBarItems();
    }

    /// <summary>
    /// Opens a new tab, optionally loading the specified file or folder into it.
    /// </summary>
    public void IG_NewTab(string? filePath = null, bool disposeForegroundShell = true)
    {
        SaveActiveTabState();

        var tab = new TabSession
        {
            Title = FormatTabTitle(filePath),
            ZoomMode = Config.ZoomMode,
        };
        _tabs.Add(tab);
        _activeTabIndex = _tabs.Count - 1;

        RestoreTabState(tab);
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            tab.CurrentFilePath = filePath;
            PrepareLoading(filePath, disposeForegroundShell);
        }

        RefreshTabBarItems();
        UpdateTabBarLayoutAndVisibility();
    }

    /// <summary>
    /// Closes the specified tab (or active tab). Closing the last tab exits the window.
    /// </summary>
    public void IG_CloseTab(int? index = null)
    {
        if (_tabs.Count <= 1)
        {
            IG_Exit();
            return;
        }

        var targetIndex = index ?? _activeTabIndex;
        if (targetIndex < 0 || targetIndex >= _tabs.Count) return;

        if (targetIndex == _activeTabIndex)
        {
            SaveActiveTabState();
        }

        var closingTab = _tabs[targetIndex];
        PushClosedTab(closingTab, targetIndex);
        _tabs.RemoveAt(targetIndex);

        if (targetIndex == _activeTabIndex)
        {
            _activeTabIndex = Math.Min(targetIndex, _tabs.Count - 1);
            RestoreTabState(_tabs[_activeTabIndex]);
        }
        else if (targetIndex < _activeTabIndex)
        {
            _activeTabIndex--;
        }

        RefreshTabBarItems();
        UpdateTabBarLayoutAndVisibility();
    }

    private void PushClosedTab(TabSession snapshot, int closedAtIndex)
    {
        _closedTabs.Push(new ClosedTabEntry(snapshot, closedAtIndex));
        if (_closedTabs.Count > MaxClosedTabs)
        {
            var kept = _closedTabs.Take(MaxClosedTabs).Reverse().ToList();
            _closedTabs.Clear();
            foreach (var item in kept) _closedTabs.Push(item);
        }
    }

    /// <summary>
    /// Reopens the most recently closed tab at its former position.
    /// </summary>
    public void IG_ReopenClosedTab()
    {
        if (_closedTabs.Count == 0)
        {
            var msg = Config.Language.TryGetValue($"{Name}.{nameof(MnuReopenClosedTab)}._Empty", out var text)
                ? text
                : "No recently closed tab to reopen.";
            PicMain.ShowMessage(msg, Config.InAppMessageDuration);
            return;
        }

        SaveActiveTabState();
        var entry = _closedTabs.Pop();
        var insertAt = Math.Clamp(entry.ClosedAtIndex, 0, _tabs.Count);
        _tabs.Insert(insertAt, entry.Snapshot);
        _activeTabIndex = insertAt;

        RestoreTabState(entry.Snapshot);
        RefreshTabBarItems();
        UpdateTabBarLayoutAndVisibility();
    }

    public void IG_NextTab()
    {
        if (_tabs.Count < 2) return;
        SwitchToTab((_activeTabIndex + 1) % _tabs.Count);
    }

    public void IG_PrevTab()
    {
        if (_tabs.Count < 2) return;
        SwitchToTab((_activeTabIndex - 1 + _tabs.Count) % _tabs.Count);
    }

    /// <summary>
    /// Reorders a tab from <paramref name="oldIndex"/> to <paramref name="newIndex"/>
    /// without reloading the displayed image.
    /// </summary>
    public void MoveTab(int oldIndex, int newIndex, bool syncTabBar = true)
    {
        if (oldIndex < 0 || oldIndex >= _tabs.Count || newIndex < 0 || newIndex >= _tabs.Count || oldIndex == newIndex)
            return;

        var moved = _tabs[oldIndex];
        _tabs.RemoveAt(oldIndex);
        _tabs.Insert(newIndex, moved);

        if (_activeTabIndex == oldIndex)
        {
            _activeTabIndex = newIndex;
        }
        else if (oldIndex < _activeTabIndex && newIndex >= _activeTabIndex)
        {
            _activeTabIndex--;
        }
        else if (oldIndex > _activeTabIndex && newIndex <= _activeTabIndex)
        {
            _activeTabIndex++;
        }

        if (syncTabBar)
        {
            RefreshTabBarItems();
        }
    }

    /// <summary>
    /// Toggles whether the tab bar stays pinned (true) or auto-hides with edge/hotspot peek (false).
    /// When fewer than 2 tabs are open, the tab bar remains hidden regardless of this setting.
    /// </summary>
    public bool IG_ToggleTabBar(bool? visible = null)
    {
        visible ??= !Config.ShowTabBar;
        Config.ShowTabBar = visible.Value;

        UpdateTabBarLayoutAndVisibility();

        if (Config.EnableWindowFit)
        {
            FitWindowToImage(false);
        }

        return Config.ShowTabBar;
    }

    /// <summary>
    /// Opens a file or folder into the current tab if it is empty, switches to an existing tab
    /// if that exact path is already open, or opens a new tab when the current tab already shows an image.
    /// </summary>
    public void OpenPathInSmartTab(string inputPath, bool disposeForegroundShell = true)
    {
        var resolved = BHelper.ResolvePath(inputPath);
        if (string.IsNullOrWhiteSpace(resolved) || BHelper.CheckPath(resolved) == PathType.Unknown)
        {
            return;
        }

        SaveActiveTabState();

        var existingIdx = FindTabIndexByFilePath(resolved);
        if (existingIdx >= 0)
        {
            SwitchToTab(existingIdx);
            return;
        }

        var activeTab = _activeTabIndex >= 0 && _activeTabIndex < _tabs.Count ? _tabs[_activeTabIndex] : null;
        var isActiveTabEmpty = activeTab != null
            && string.IsNullOrEmpty(activeTab.CurrentFilePath)
            && Local.Images.Length == 0;

        if (isActiveTabEmpty)
        {
            PrepareLoading(resolved, disposeForegroundShell);
            UpdateActiveTabTitle(resolved);
            return;
        }

        IG_NewTab(resolved, disposeForegroundShell);
    }

    /// <summary>
    /// Opens files dropped onto the tab bar or viewer, each in its own tab.
    /// </summary>
    public void OpenFilesInNewTabs(string[] filePaths, bool disposeForegroundShell = true)
    {
        if (filePaths == null || filePaths.Length == 0) return;

        foreach (var raw in filePaths)
        {
            OpenPathInSmartTab(raw, disposeForegroundShell);
        }
    }

    /// <summary>
    /// Handles a second Explorer launch routed to this single instance by opening
    /// the image in a new tab (or activating an existing tab already showing that file).
    /// </summary>
    public void OpenFilesFromExternalInstance(string[] args)
    {
        var pathToLoad = Program.InputImagePathFromArgs;
        if (string.IsNullOrWhiteSpace(pathToLoad))
        {
            return;
        }

        OpenPathInSmartTab(pathToLoad, disposeForegroundShell: false);
    }

    private int FindTabIndexByFilePath(string resolvedPath)
    {
        for (var i = 0; i < _tabs.Count; i++)
        {
            if (string.Equals(_tabs[i].CurrentFilePath, resolvedPath, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }
}
