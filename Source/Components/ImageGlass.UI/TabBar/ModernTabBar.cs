// ImageCrystal custom additions, GPL-3.0-or-later.
using ImageGlass.Base;
using ImageGlass.Base.WinApi;
using System.ComponentModel;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ImageGlass.UI;

public sealed record ModernTabItem(Guid Id, string Title, string Tooltip);

public sealed class TabIndexEventArgs(int index) : EventArgs
{
    public int Index { get; } = index;
}

public sealed class TabFilesDroppedEventArgs(string[] filePaths) : EventArgs
{
    public string[] FilePaths { get; } = filePaths;
}

public sealed class TabMovedEventArgs(int oldIndex, int newIndex) : EventArgs
{
    public int OldIndex { get; } = oldIndex;
    public int NewIndex { get; } = newIndex;
}

/// <summary>
/// Windows 11-style themed tab strip supporting hover-only mouse wheel scroll,
/// touch drag scrolling, middle-click close, and file drag-and-drop.
/// </summary>
public class ModernTabBar : Control
{
    private const int WM_POINTERUPDATE = 0x0245;
    private const int WM_POINTERDOWN = 0x0246;
    private const int WM_POINTERUP = 0x0247;
    private const int WM_POINTERCAPTURECHANGED = 0x024C;
    private const int PT_TOUCH = 2;

    [DllImport("user32.dll")]
    private static extern bool GetPointerType(uint pointerId, out int pointerType);

    private readonly List<ModernTabItem> _tabs = [];
    private readonly List<Rectangle> _tabRects = [];
    private readonly List<Rectangle> _closeRects = [];
    private Rectangle _newTabRect;
    private Rectangle _stripViewport;

    private readonly ToolTip _tooltip = new()
    {
        AutoPopDelay = 5000,
        InitialDelay = 450,
        ReshowDelay = 200,
        ShowAlways = true,
    };

    private int _selectedIndex = -1;
    private int _hoveredTabIndex = -1;
    private int _hoveredCloseIndex = -1;
    private bool _hoveredNewTab;
    private int _tooltipTabIndex = -1;

    private int _middleDownTabIndex = -1;
    private int _scrollOffset;
    private int _maxScrollOffset;

    // Drag / touch scroll & mouse tab-reorder state
    private bool _isPointerDragging;
    private bool _pointerDragMoved;
    private uint _activeTouchPointerId;
    private int _dragStartX;
    private int _dragStartScrollOffset;
    private int _leftDownTabIndex = -1;
    private int _leftDownCloseIndex = -1;
    private bool _leftDownNewTab;
    private int _reorderingTabIndex = -1;
    private bool _isReordering;
    private int _reorderGrabOffsetX;
    private int _reorderCurrentX;

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public IgTheme? Theme { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool EnableTransparent { get; set; } = true;

    /// <summary>
    /// When true, renders an opaque elevated surface so the auto-hide overlay
    /// stays clearly legible over any image.
    /// </summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool IsOverlayMode { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            var clamped = _tabs.Count == 0 ? -1 : Math.Clamp(value, 0, _tabs.Count - 1);
            if (_selectedIndex == clamped) return;
            _selectedIndex = clamped;
            EnsureTabVisible(_selectedIndex);
            Invalidate();
        }
    }

    public IReadOnlyList<ModernTabItem> Tabs => _tabs;

    public bool IsDraggingOrTouching => _isPointerDragging || _isReordering;

    public event EventHandler<TabIndexEventArgs>? TabSelected;
    public event EventHandler<TabIndexEventArgs>? TabCloseRequested;
    public event EventHandler<TabMovedEventArgs>? TabMoved;
    public event EventHandler? NewTabRequested;
    public event EventHandler<TabFilesDroppedEventArgs>? FilesDropped;

    public ModernTabBar()
    {
        Name = "TabBar";
        SetStyle(
            ControlStyles.AllPaintingInWmPaint
            | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw
            | ControlStyles.UserPaint
            | ControlStyles.SupportsTransparentBackColor,
            true);
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        AllowDrop = true;
        UpdateDpiHeight();
    }

    public void UpdateDpiHeight()
    {
        Height = this.ScaleToDpi(34);
        RecalculateLayout();
        Invalidate();
    }

    public void UpdateTheme()
    {
        if (Theme != null)
        {
            BackColor = Theme.Colors.ToolbarBgColor;
            ForeColor = Theme.Colors.ToolbarTextColor;
        }
        Invalidate();
    }

    public void SetTabs(IEnumerable<ModernTabItem> items, int selectedIndex)
    {
        _tabs.Clear();
        _tabs.AddRange(items);
        _selectedIndex = _tabs.Count == 0 ? -1 : Math.Clamp(selectedIndex, 0, _tabs.Count - 1);
        _hoveredTabIndex = -1;
        _hoveredCloseIndex = -1;
        _tooltipTabIndex = -1;
        RecalculateLayout();
        EnsureTabVisible(_selectedIndex);
        Invalidate();
    }

    public bool IsCursorOver()
    {
        if (!Visible || !IsHandleCreated) return false;
        var pt = PointToClient(Cursor.Position);
        return ClientRectangle.Contains(pt);
    }

    /// <summary>
    /// Scrolls the tab strip horizontally from mouse wheel delta.
    /// Returns true if the cursor is over the tab bar (event should be consumed).
    /// </summary>
    public bool HandleWheelDelta(int delta)
    {
        if (!Visible || !IsCursorOver()) return false;
        if (_maxScrollOffset <= 0) return true;

        var step = this.ScaleToDpi(48);
        var next = _scrollOffset - Math.Sign(delta) * step;
        SetScrollOffset(next);
        return true;
    }

    public void EnsureTabVisible(int index)
    {
        RecalculateLayout();
        if (index < 0 || index >= _tabRects.Count || _maxScrollOffset <= 0) return;

        var rect = _tabRects[index];
        if (rect.Left < _stripViewport.Left)
        {
            SetScrollOffset(_scrollOffset - (_stripViewport.Left - rect.Left));
        }
        else if (rect.Right > _stripViewport.Right)
        {
            SetScrollOffset(_scrollOffset + (rect.Right - _stripViewport.Right));
        }
    }

    private void SetScrollOffset(int value)
    {
        var clamped = Math.Clamp(value, 0, _maxScrollOffset);
        if (clamped == _scrollOffset) return;

        _scrollOffset = clamped;
        RecalculateLayout();
        UpdateHoverState(PointToClient(Cursor.Position));
        Invalidate();
    }

    private void RecalculateLayout()
    {
        _tabRects.Clear();
        _closeRects.Clear();

        var padX = this.ScaleToDpi(6);
        var padTop = this.ScaleToDpi(4);
        var padBottom = this.ScaleToDpi(3);
        var tabGap = this.ScaleToDpi(3);
        var newBtnSize = this.ScaleToDpi(26);
        var closeBtnSize = this.ScaleToDpi(18);
        var closeRightPad = this.ScaleToDpi(6);
        var tabHeight = Math.Max(this.ScaleToDpi(22), Height - padTop - padBottom);
        var tabTop = padTop;

        var reservedRight = padX + newBtnSize + tabGap;
        var availableStripWidth = Math.Max(0, Width - padX - reservedRight);
        _stripViewport = new Rectangle(padX, 0, availableStripWidth, Height);

        var minTabW = this.ScaleToDpi(108);
        var maxTabW = this.ScaleToDpi(220);
        var count = _tabs.Count;

        int tabWidth = maxTabW;
        if (count > 0 && availableStripWidth > 0)
        {
            var idealWidth = (availableStripWidth - tabGap * (count - 1)) / count;
            tabWidth = Math.Clamp(idealWidth, minTabW, maxTabW);
        }

        var totalContentWidth = count > 0
            ? count * tabWidth + tabGap * (count - 1)
            : 0;

        _maxScrollOffset = Math.Max(0, totalContentWidth - availableStripWidth);
        _scrollOffset = Math.Clamp(_scrollOffset, 0, _maxScrollOffset);

        var x = padX - _scrollOffset;
        for (var i = 0; i < count; i++)
        {
            var tabRect = new Rectangle(x, tabTop, tabWidth, tabHeight);
            _tabRects.Add(tabRect);

            var closeRect = new Rectangle(
                tabRect.Right - closeRightPad - closeBtnSize,
                tabRect.Top + (tabRect.Height - closeBtnSize) / 2,
                closeBtnSize,
                closeBtnSize);
            _closeRects.Add(closeRect);

            x += tabWidth + tabGap;
        }

        var newBtnX = _maxScrollOffset > 0
            ? Width - padX - newBtnSize
            : Math.Min(Width - padX - newBtnSize, padX + totalContentWidth + (count > 0 ? tabGap : 0));
        _newTabRect = new Rectangle(
            newBtnX,
            tabTop + (tabHeight - newBtnSize) / 2,
            newBtnSize,
            newBtnSize);
    }

    private int HitTestTab(Point pt)
    {
        if (!_stripViewport.Contains(pt)) return -1;
        for (var i = 0; i < _tabRects.Count; i++)
        {
            if (_tabRects[i].Contains(pt)) return i;
        }
        return -1;
    }

    private int HitTestClose(Point pt)
    {
        var tabIdx = HitTestTab(pt);
        if (tabIdx >= 0 && _closeRects[tabIdx].Contains(pt)) return tabIdx;
        return -1;
    }

    private void UpdateHoverState(Point pt)
    {
        var newTab = HitTestTab(pt);
        var newClose = HitTestClose(pt);
        var newAdd = _newTabRect.Contains(pt);

        if (newTab != _hoveredTabIndex || newClose != _hoveredCloseIndex || newAdd != _hoveredNewTab)
        {
            _hoveredTabIndex = newTab;
            _hoveredCloseIndex = newClose;
            _hoveredNewTab = newAdd;
            Invalidate();
        }

        if (_tooltipTabIndex != newTab)
        {
            _tooltipTabIndex = newTab;
            if (newTab >= 0 && newTab < _tabs.Count && !string.IsNullOrEmpty(_tabs[newTab].Tooltip))
            {
                _tooltip.SetToolTip(this, _tabs[newTab].Tooltip);
            }
            else
            {
                _tooltip.SetToolTip(this, string.Empty);
            }
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        RecalculateLayout();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        _ = HandleWheelDelta(e.Delta);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);

        if (_reorderingTabIndex >= 0 && _activeTouchPointerId == 0 && e.Button == MouseButtons.Left)
        {
            if (UpdateTabReorderDrag(e.X, captureMouse: true))
            {
                return;
            }
        }

        UpdateHoverState(e.Location);
    }

    private bool UpdateTabReorderDrag(int pointerX, bool captureMouse)
    {
        var dx = pointerX - _dragStartX;
        if (!_isReordering && Math.Abs(dx) >= this.ScaleToDpi(6))
        {
            _isReordering = true;
            if (captureMouse) Capture = true;
            if (_reorderingTabIndex != _selectedIndex)
            {
                TabSelected?.Invoke(this, new(_reorderingTabIndex));
            }
        }

        if (!_isReordering || _reorderingTabIndex < 0 || _reorderingTabIndex >= _tabRects.Count)
        {
            return false;
        }

        _reorderCurrentX = pointerX;

        // Auto-scroll strip when dragging near left/right edges of an overflowing tab bar
        var edgeZone = this.ScaleToDpi(24);
        if (_maxScrollOffset > 0)
        {
            if (pointerX < _stripViewport.Left + edgeZone)
                SetScrollOffset(_scrollOffset - this.ScaleToDpi(10));
            else if (pointerX > _stripViewport.Right - edgeZone)
                SetScrollOffset(_scrollOffset + this.ScaleToDpi(10));
        }

        var draggedWidth = _tabRects[_reorderingTabIndex].Width;
        var dragLeft = Math.Clamp(_reorderCurrentX - _reorderGrabOffsetX,
            _stripViewport.Left,
            Math.Max(_stripViewport.Left, _stripViewport.Right - draggedWidth));
        var dragMidX = dragLeft + draggedWidth / 2;

        if (_reorderingTabIndex > 0)
        {
            var prevRect = _tabRects[_reorderingTabIndex - 1];
            if (dragMidX < prevRect.Left + prevRect.Width / 2)
            {
                SwapTabVisualOrder(_reorderingTabIndex, _reorderingTabIndex - 1);
                _reorderingTabIndex--;
            }
        }
        if (_reorderingTabIndex < _tabs.Count - 1)
        {
            var nextRect = _tabRects[_reorderingTabIndex + 1];
            if (dragMidX > nextRect.Left + nextRect.Width / 2)
            {
                SwapTabVisualOrder(_reorderingTabIndex, _reorderingTabIndex + 1);
                _reorderingTabIndex++;
            }
        }

        Invalidate();
        return true;
    }

    private void SwapTabVisualOrder(int fromIndex, int toIndex)
    {
        if (fromIndex < 0 || fromIndex >= _tabs.Count || toIndex < 0 || toIndex >= _tabs.Count || fromIndex == toIndex)
            return;

        (_tabs[fromIndex], _tabs[toIndex]) = (_tabs[toIndex], _tabs[fromIndex]);

        if (_selectedIndex == fromIndex) _selectedIndex = toIndex;
        else if (_selectedIndex == toIndex) _selectedIndex = fromIndex;

        RecalculateLayout();
        TabMoved?.Invoke(this, new(fromIndex, toIndex));
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (_isReordering)
        {
            _isReordering = false;
            _reorderingTabIndex = -1;
            Invalidate();
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hoveredTabIndex = -1;
        _hoveredCloseIndex = -1;
        _hoveredNewTab = false;
        _tooltipTabIndex = -1;
        _tooltip.SetToolTip(this, string.Empty);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);

        if (e.Button == MouseButtons.Middle)
        {
            _middleDownTabIndex = HitTestTab(e.Location);
            return;
        }

        if (e.Button == MouseButtons.Left)
        {
            _leftDownCloseIndex = HitTestClose(e.Location);
            _leftDownTabIndex = HitTestTab(e.Location);
            _leftDownNewTab = _newTabRect.Contains(e.Location);

            if (_leftDownTabIndex >= 0 && _leftDownCloseIndex < 0 && _tabs.Count > 1)
            {
                _reorderingTabIndex = _leftDownTabIndex;
                _isReordering = false;
                _dragStartX = e.X;
                _reorderCurrentX = e.X;
                _reorderGrabOffsetX = e.X - _tabRects[_leftDownTabIndex].Left;
            }
            else
            {
                _reorderingTabIndex = -1;
                _isReordering = false;
            }
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);

        if (e.Button == MouseButtons.Middle)
        {
            var upTab = HitTestTab(e.Location);
            var downTab = _middleDownTabIndex;
            _middleDownTabIndex = -1;
            if (downTab >= 0 && downTab == upTab)
            {
                TabCloseRequested?.Invoke(this, new(downTab));
            }
            return;
        }

        if (e.Button == MouseButtons.Left)
        {
            var wasReordered = _isReordering;
            _isReordering = false;
            _reorderingTabIndex = -1;
            if (Capture) Capture = false;

            if (wasReordered)
            {
                Invalidate();
                return;
            }

            var wasDragged = _isPointerDragging && _pointerDragMoved;
            _isPointerDragging = false;
            _pointerDragMoved = false;

            if (wasDragged) return;

            var upClose = HitTestClose(e.Location);
            if (_leftDownCloseIndex >= 0 && upClose == _leftDownCloseIndex)
            {
                TabCloseRequested?.Invoke(this, new(upClose));
                return;
            }

            if (_leftDownNewTab && _newTabRect.Contains(e.Location))
            {
                NewTabRequested?.Invoke(this, EventArgs.Empty);
                return;
            }

            var upTab = HitTestTab(e.Location);
            if (_leftDownTabIndex >= 0 && upTab == _leftDownTabIndex)
            {
                TabSelected?.Invoke(this, new(upTab));
            }
        }
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg is WM_POINTERDOWN or WM_POINTERUPDATE or WM_POINTERUP or WM_POINTERCAPTURECHANGED)
        {
            var pointerId = (uint)((long)m.WParam & 0xFFFF);
            var isTouch = GetPointerType(pointerId, out var pType) && pType == PT_TOUCH;

            if (isTouch || (m.Msg is WM_POINTERUP or WM_POINTERCAPTURECHANGED && _activeTouchPointerId == pointerId))
            {
                var lParam = (long)m.LParam;
                var screenX = (short)(lParam & 0xFFFF);
                var screenY = (short)((lParam >> 16) & 0xFFFF);
                var pt = PointToClient(new Point(screenX, screenY));

                if (m.Msg == WM_POINTERDOWN)
                {
                    _activeTouchPointerId = pointerId;
                    _isPointerDragging = true;
                    _pointerDragMoved = false;
                    _dragStartX = pt.X;
                    _dragStartScrollOffset = _scrollOffset;
                    _leftDownCloseIndex = HitTestClose(pt);
                    _leftDownTabIndex = HitTestTab(pt);
                    _leftDownNewTab = _newTabRect.Contains(pt);

                    // Prioritize touch drag-to-reorder on tabs (with edge auto-scroll if overflowing)
                    if (_leftDownTabIndex >= 0 && _leftDownCloseIndex < 0 && _tabs.Count > 1)
                    {
                        _reorderingTabIndex = _leftDownTabIndex;
                        _isReordering = false;
                        _reorderCurrentX = pt.X;
                        _reorderGrabOffsetX = pt.X - _tabRects[_leftDownTabIndex].Left;
                    }
                    else
                    {
                        _reorderingTabIndex = -1;
                        _isReordering = false;
                    }

                    UpdateHoverState(pt);
                    m.Result = IntPtr.Zero;
                    return;
                }

                if (m.Msg == WM_POINTERUPDATE && _isPointerDragging && _activeTouchPointerId == pointerId)
                {
                    if (_reorderingTabIndex >= 0)
                    {
                        if (UpdateTabReorderDrag(pt.X, captureMouse: false))
                        {
                            _pointerDragMoved = true;
                        }
                    }
                    else
                    {
                        var dx = pt.X - _dragStartX;
                        if (!_pointerDragMoved && Math.Abs(dx) >= this.ScaleToDpi(8))
                        {
                            _pointerDragMoved = true;
                        }
                        if (_pointerDragMoved && _maxScrollOffset > 0)
                        {
                            SetScrollOffset(_dragStartScrollOffset - dx);
                        }
                    }
                    m.Result = IntPtr.Zero;
                    return;
                }

                if (m.Msg is WM_POINTERUP or WM_POINTERCAPTURECHANGED && _activeTouchPointerId == pointerId)
                {
                    var wasReordered = _isReordering;
                    var wasDragged = _pointerDragMoved || wasReordered;
                    _isPointerDragging = false;
                    _pointerDragMoved = false;
                    _isReordering = false;
                    _reorderingTabIndex = -1;
                    _activeTouchPointerId = 0;

                    if (wasReordered)
                    {
                        Invalidate();
                    }
                    else if (m.Msg == WM_POINTERUP && !wasDragged)
                    {
                        var upClose = HitTestClose(pt);
                        if (_leftDownCloseIndex >= 0 && upClose == _leftDownCloseIndex)
                        {
                            TabCloseRequested?.Invoke(this, new(upClose));
                        }
                        else if (_leftDownNewTab && _newTabRect.Contains(pt))
                        {
                            NewTabRequested?.Invoke(this, EventArgs.Empty);
                        }
                        else
                        {
                            var upTab = HitTestTab(pt);
                            if (_leftDownTabIndex >= 0 && upTab == _leftDownTabIndex)
                            {
                                TabSelected?.Invoke(this, new(upTab));
                            }
                        }
                    }

                    m.Result = IntPtr.Zero;
                    return;
                }
            }
        }

        base.WndProc(ref m);
    }

    protected override void OnDragEnter(DragEventArgs drgevent)
    {
        base.OnDragEnter(drgevent);
        if (drgevent.Data?.GetDataPresent(DataFormats.FileDrop) == true)
        {
            drgevent.Effect = DragDropEffects.Copy;
        }
    }

    protected override void OnDragDrop(DragEventArgs drgevent)
    {
        base.OnDragDrop(drgevent);
        if (drgevent.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            FilesDropped?.Invoke(this, new(files));
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        var isDark = Theme?.Settings.IsDarkMode ?? true;
        Color bg;
        if (IsOverlayMode)
        {
            var baseBg = Theme?.Colors.ToolbarBgColor ?? (isDark ? Color.FromArgb(30, 34, 40) : Color.FromArgb(243, 243, 243));
            bg = Color.FromArgb(245, baseBg.R, baseBg.G, baseBg.B);
        }
        else if (!EnableTransparent && TopLevelControl != null)
        {
            e.Graphics.Clear(TopLevelControl.BackColor);
            bg = Theme?.Colors.ToolbarBgColor ?? BackColor;
        }
        else
        {
            base.OnPaintBackground(e);
            bg = Theme?.Colors.ToolbarBgColor ?? BackColor;
        }

        using var bgBrush = new SolidBrush(bg);
        e.Graphics.FillRectangle(bgBrush, e.ClipRectangle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;

        var isDark = Theme?.Settings.IsDarkMode ?? true;
        var textColor = Theme?.Colors.ToolbarTextColor ?? (isDark ? Color.Gainsboro : Color.FromArgb(32, 32, 32));
        if (textColor.A == 0) textColor = isDark ? Color.Gainsboro : Color.FromArgb(32, 32, 32);

        var accent = WinColorsApi.GetAccentColor(true);
        var activeTabBg = isDark ? Color.FromArgb(225, 48, 52, 60) : Color.FromArgb(245, 255, 255, 255);
        var hoverTabBg = isDark ? Color.FromArgb(130, 62, 66, 75) : Color.FromArgb(150, 226, 230, 236);
        var closeHoverBg = isDark ? Color.FromArgb(160, 90, 96, 108) : Color.FromArgb(160, 200, 206, 214);
        var separatorColor = isDark ? Color.FromArgb(65, 255, 255, 255) : Color.FromArgb(55, 0, 0, 0);
        var inactiveTextColor = Color.FromArgb(200, textColor.R, textColor.G, textColor.B);
        var cornerRadius = this.ScaleToDpi(6);

        // Clip tabs to viewport strip so scrolled tabs never bleed over the '+' button
        var prevClip = g.Clip;
        g.SetClip(_stripViewport);

        void DrawSingleTab(int i, Rectangle rect, Rectangle closeRect, bool forceElevated)
        {
            if (rect.Right < _stripViewport.Left || rect.Left > _stripViewport.Right) return;

            var isActive = i == _selectedIndex || forceElevated;
            var isHovered = i == _hoveredTabIndex;

            if (isActive || isHovered)
            {
                using var path = CreateRoundedRect(rect, cornerRadius);
                using var fill = new SolidBrush(isActive ? activeTabBg : hoverTabBg);
                g.FillPath(fill, path);

                if (isActive)
                {
                    var borderCol = isDark ? Color.FromArgb(80, 255, 255, 255) : Color.FromArgb(50, 0, 0, 0);
                    using var borderPen = new Pen(borderCol, 1f);
                    g.DrawPath(borderPen, path);

                    // Subtle accent indicator bar on the active tab
                    var barH = Math.Max(2, this.ScaleToDpi(2));
                    var barPad = this.ScaleToDpi(10);
                    var barRect = new Rectangle(rect.Left + barPad, rect.Bottom - barH, Math.Max(8, rect.Width - barPad * 2), barH);
                    using var accentBrush = new SolidBrush(accent);
                    g.FillRectangle(accentBrush, barRect);
                }
            }
            else if (i > 0 && i - 1 != _selectedIndex && i - 1 != _hoveredTabIndex && !_isReordering)
            {
                using var sepPen = new Pen(separatorColor, 1f);
                var sepPad = this.ScaleToDpi(6);
                g.DrawLine(sepPen, rect.Left - this.ScaleToDpi(2), rect.Top + sepPad, rect.Left - this.ScaleToDpi(2), rect.Bottom - sepPad);
            }

            // Tab title
            var textPadL = this.ScaleToDpi(10);
            var textPadR = this.ScaleToDpi(4);
            var textRect = new Rectangle(
                rect.Left + textPadL,
                rect.Top,
                Math.Max(8, closeRect.Left - (rect.Left + textPadL) - textPadR),
                rect.Height);

            TextRenderer.DrawText(
                g,
                _tabs[i].Title,
                Font,
                textRect,
                isActive ? textColor : inactiveTextColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);

            // Close 'x' button (shown on active or hovered tab)
            if (isActive || isHovered)
            {
                if (!forceElevated && _hoveredCloseIndex == i)
                {
                    using var closeBg = new SolidBrush(closeHoverBg);
                    g.FillEllipse(closeBg, closeRect);
                }

                var glyphPad = this.ScaleToDpi(5);
                using var glyphPen = new Pen(isActive ? textColor : inactiveTextColor, Math.Max(1.2f, this.ScaleToDpi(1.3f)));
                glyphPen.StartCap = LineCap.Round;
                glyphPen.EndCap = LineCap.Round;
                g.DrawLine(glyphPen, closeRect.Left + glyphPad, closeRect.Top + glyphPad, closeRect.Right - glyphPad, closeRect.Bottom - glyphPad);
                g.DrawLine(glyphPen, closeRect.Right - glyphPad, closeRect.Top + glyphPad, closeRect.Left + glyphPad, closeRect.Bottom - glyphPad);
            }
        }

        for (var i = 0; i < _tabs.Count; i++)
        {
            if (_isReordering && i == _reorderingTabIndex) continue;
            DrawSingleTab(i, _tabRects[i], _closeRects[i], forceElevated: false);
        }

        // Draw dragged tab floating smoothly on top of other tabs
        if (_isReordering && _reorderingTabIndex >= 0 && _reorderingTabIndex < _tabRects.Count)
        {
            var baseRect = _tabRects[_reorderingTabIndex];
            var baseClose = _closeRects[_reorderingTabIndex];
            var dragLeft = Math.Clamp(_reorderCurrentX - _reorderGrabOffsetX,
                _stripViewport.Left,
                Math.Max(_stripViewport.Left, _stripViewport.Right - baseRect.Width));
            var shiftX = dragLeft - baseRect.Left;
            var dragRect = new Rectangle(dragLeft, baseRect.Top, baseRect.Width, baseRect.Height);
            var dragClose = new Rectangle(baseClose.Left + shiftX, baseClose.Top, baseClose.Width, baseClose.Height);
            DrawSingleTab(_reorderingTabIndex, dragRect, dragClose, forceElevated: true);
        }

        g.Clip = prevClip;

        // '+' new tab button
        if (_hoveredNewTab)
        {
            using var addPath = CreateRoundedRect(_newTabRect, this.ScaleToDpi(5));
            using var addBg = new SolidBrush(hoverTabBg);
            g.FillPath(addBg, addPath);
        }

        var plusArm = this.ScaleToDpi(5);
        var cx = _newTabRect.Left + _newTabRect.Width / 2f;
        var cy = _newTabRect.Top + _newTabRect.Height / 2f;
        using var plusPen = new Pen(textColor, Math.Max(1.3f, this.ScaleToDpi(1.5f)));
        plusPen.StartCap = LineCap.Round;
        plusPen.EndCap = LineCap.Round;
        g.DrawLine(plusPen, cx - plusArm, cy, cx + plusArm, cy);
        g.DrawLine(plusPen, cx, cy - plusArm, cx, cy + plusArm);

        // Subtle separator line along the overlay edge
        if (IsOverlayMode)
        {
            var edgeCol = isDark ? Color.FromArgb(95, 255, 255, 255) : Color.FromArgb(75, 0, 0, 0);
            using var edgePen = new Pen(edgeCol, 1f);
            g.DrawRectangle(edgePen, 0, 0, Width - 1, Height - 1);
        }
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Max(2, radius * 2);
        var arc = new Rectangle(bounds.Location, new Size(d, d));

        path.AddArc(arc, 180, 90);
        arc.X = bounds.Right - d;
        path.AddArc(arc, 270, 90);
        arc.Y = bounds.Bottom - d;
        path.AddArc(arc, 0, 90);
        arc.X = bounds.Left;
        path.AddArc(arc, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tooltip.Dispose();
        }
        base.Dispose(disposing);
    }
}
