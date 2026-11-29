// ImageCrystal, copyright (C) 2026 xenon. SPDX-License-Identifier: GPL-3.0-or-later
using D2Phap.DXControl;
using DirectN;
using ImageGlass.Base;
using ImageGlass.Base.Diagnostics;
using WicNet;

namespace ImageGlass.Viewer;

public partial class ViewerCanvas
{
    private WicBitmapSource? _minimizedPixels;
    private IComObject<ID2D1Bitmap1>? _minimizedTexture;
    private RectangleF _minimizedBounds;
    public bool IsImageOffloaded => _minimizedPixels != null;
    public event Action<Action>? OffloadedImageRequested;

    private RectangleF GetDrawableArea()
    {
        var area = DrawingArea;
        // A photo can finish loading after WinForms has collapsed the canvas.
        if (area.IsEmpty && TopLevelControl is Form { WindowState: FormWindowState.Minimized })
            return _lastDrawableArea;
        return area;
    }

    // Called on the UI thread before the minimize message can change the viewport.
    public bool TryOffloadImage()
    {
        var device = Device;
        if (device == null || _d2dImage == null || !IsReady || IsImageOffloaded || UseWebview2
            || _isPreviewing || CanImageAnimate || _isColorInverted || EnableSelection || _ownsWicImage
            || _imageDrawingState == ImageDrawingState.NotStarted || _srcRect.IsEmpty) return false;

        device.Object.GetDpi(out var dpiX, out var dpiY);
        var pixels = device.Object.GetUnitMode() == D2D1_UNIT_MODE.D2D1_UNIT_MODE_PIXELS;
        var scaleX = pixels ? 1f : dpiX / 96f;
        var scaleY = pixels ? 1f : dpiY / 96f;
        // Align the offscreen target to device pixels, including subpixel image placement.
        // The last drawn rectangle is already clipped to the viewer. WinForms can
        // collapse DrawingArea to zero before sending the minimize message.
        var visible = _destRect;
        if (visible.Width <= 0 || visible.Height <= 0) return false;
        var left = (int)MathF.Floor(visible.Left * scaleX);
        var top = (int)MathF.Floor(visible.Top * scaleY);
        var width = (int)MathF.Ceiling(visible.Right * scaleX) - left;
        var height = (int)MathF.Ceiling(visible.Bottom * scaleY) - top;
        var area = (long)width * height;
        if (area <= 0 || area > 16_777_216 || SourceWidth * SourceHeight < Math.Max(2_000_000, area * 2))
            return false;

        var bounds = new RectangleF(left / scaleX, top / scaleY, width / scaleX, height / scaleY);
        var dest = _destRect;
        dest.Offset(-bounds.X, -bounds.Y);
        var size = new D2D_SIZE_U { width = (uint)width, height = (uint)height };
        var props = new D2D1_BITMAP_PROPERTIES1
        {
            bitmapOptions = D2D1_BITMAP_OPTIONS.D2D1_BITMAP_OPTIONS_TARGET,
            pixelFormat = new D2D1_PIXEL_FORMAT
            {
                alphaMode = D2D1_ALPHA_MODE.D2D1_ALPHA_MODE_PREMULTIPLIED,
                format = DXGI_FORMAT.DXGI_FORMAT_B8G8R8A8_UNORM,
            },
            dpiX = dpiX,
            dpiY = dpiY,
        };

        using var target = device.CreateBitmap<ID2D1Bitmap1>(size, props);
        device.Object.GetTarget(out var oldTarget);
        using var previous = new ComObject<ID2D1Image>(oldTarget);
        device.SetTarget(target);
        try
        {
            device.BeginDraw();
            try
            {
                device.Clear();
                D2Graphics.DrawBitmap(_d2dImage, dest, _srcRect, (InterpolationMode)CurrentInterpolation);
            }
            finally { device.EndDraw(); }
        }
        finally { device.SetTarget(previous); }

        props.bitmapOptions = D2D1_BITMAP_OPTIONS.D2D1_BITMAP_OPTIONS_CPU_READ | D2D1_BITMAP_OPTIONS.D2D1_BITMAP_OPTIONS_CANNOT_DRAW;
        using var readback = device.CreateBitmap<ID2D1Bitmap1>(size, props);
        readback.CopyFromBitmap(target);
        var preview = new WicBitmapSource(width, height, WicPixelFormat.GUID_WICPixelFormat32bppPBGRA);
        try
        {
            var map = readback.Map(D2D1_MAP_OPTIONS.D2D1_MAP_OPTIONS_READ);
            try
            {
                // Copy premultiplied pixels as-is, preserving alpha and avoiding a managed image buffer.
                preview.WithLock(WICBitmapLockFlags.WICBitmapLockWrite, locked =>
                {
                    unsafe
                    {
                        for (var row = 0; row < height; row++)
                        {
                            var from = new ReadOnlySpan<byte>((byte*)map.bits + row * map.pitch, width * 4);
                            var to = new Span<byte>((byte*)locked.DataPointer + row * locked.Stride, width * 4);
                            from.CopyTo(to);
                        }
                    }
                });
            }
            finally { readback.Unmap(); }
        }
        catch { preview.Dispose(); throw; }

        _minimizedPixels = preview;
        _minimizedBounds = bounds;
        _animationSource = AnimationSource.None;
        RequestUpdateFrame = false;
        MemoryProbe.Track(preview, "wic.minimized-viewport", area * 4, "Premultiplied viewport pixels");
        MemoryProbe.MarkDisposed(_d2dImage);
        DXHelper.DisposeD2D1Bitmap(ref _d2dImage);
        // This static image's WIC source is borrowed. Its owner releases it after the swap.
        _wicImage = null;
        return true;
    }

    public bool TryRestoreOffloadedImage(WicBitmapSource image)
    {
        if (!IsImageOffloaded || Device == null || image.Width != SourceWidth || image.Height != SourceHeight)
            return false;

        var bitmap = DXHelper.ToD2D1Bitmap(Device, image);
        if (bitmap == null) return false;
        _d2dImage = bitmap;
        _wicImage = image;
        MemoryProbe.Track(bitmap, "gpu.main-image", (long)image.Width * image.Height * 4, "Restored full image texture");
        DisposeMinimizedImage();
        CalculateDrawingRegion();
        Invalidate();
        return true;
    }

    private void DrawMinimizedImage(DXGraphics graphics)
    {
        if (TopLevelControl is Form { WindowState: FormWindowState.Minimized }) return;
        _minimizedTexture ??= DXHelper.ToD2D1Bitmap(Device, _minimizedPixels);
        graphics.DrawBitmap(_minimizedTexture, _minimizedBounds, null, InterpolationMode.NearestNeighbor);
    }

    public void ReleaseMinimizedPreviewTexture() => DXHelper.DisposeD2D1Bitmap(ref _minimizedTexture);

    private void DisposeMinimizedImage()
    {
        DXHelper.DisposeD2D1Bitmap(ref _minimizedTexture);
        MemoryProbe.MarkDisposed(_minimizedPixels);
        _minimizedPixels?.Dispose();
        _minimizedPixels = null;
    }
}
