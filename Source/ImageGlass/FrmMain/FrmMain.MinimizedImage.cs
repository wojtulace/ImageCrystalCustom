// ImageCrystal, copyright (C) 2026 xenon. SPDX-License-Identifier: GPL-3.0-or-later
using ImageGlass.Base;
using ImageGlass.Base.Diagnostics;
using ImageGlass.Base.Photoing.Codecs;
using ImageGlass.Settings;
using System.Diagnostics;
using System.IO;

namespace ImageGlass;

public partial class FrmMain
{
    private const int WmSize = 0x0005;
    private const int SizeMinimized = 1;
    private const int MaxDeferredViewActions = 32;
    private readonly List<Action> _deferredViewActions = [];
    private Task<bool>? _minimizedReload;
    private CancellationTokenSource? _minimizedReloadCancellation;
    private CodecReadOptions? _offloadedReadOptions;

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WmSize && m.WParam == SizeMinimized && PicMain != null)
        {
            if (PicMain.IsImageOffloaded) PicMain.ReleaseMinimizedPreviewTexture();
            else TryOffloadMinimizedPhoto();
        }
        base.WndProc(ref m);
    }

    private void TryOffloadMinimizedPhoto(bool imageJustLoaded = false)
    {
        if (_sessionPhotoPath is not { } path || (!imageJustLoaded && Local.IsBusy)
            || (_minimizedReload != null && _minimizedReloadCancellation is { IsCancellationRequested: false })
            || PicMain.IsImageOffloaded || Local.Metadata?.FrameCount != 1 || Local.ImageTransform.HasChanges
            || Local.ImageChannels != ColorChannels.RGBA || PicMain.ShowMotionButton
            || Local.Tools.Values.Any(tool => tool.Visible)) return;

        var extension = Path.GetExtension(path);
        if (!extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".jfif", StringComparison.OrdinalIgnoreCase)
            && !extension.Equals(".png", StringComparison.OrdinalIgnoreCase)) return;

        try
        {
            Config.ReloadPhotoPreferences(force: false);
            if (!Config.SaveMemoryOnMinimize) return;
            using var phase = MemoryProbe.Begin("viewer.offload-minimized-image");
            if (!PicMain.TryOffloadImage()) return;
            _offloadedReadOptions = Local.Images.ReadOptions with { FirstFrameOnly = true };
            SetOwnedDisplayedPhoto(null);
            Local.Images.ClearCache();
            CaptureMemoryState();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException
            or ArgumentException or OutOfMemoryException or IOException)
        {
            Debug.WriteLine($"Could not offload minimized photo: {ex.Message}");
            if (MemoryProbe.Enabled) MemoryProbe.Capture("viewer.offload-failed", new { ex.HResult, ex.Message });
        }
    }

    private void QueueOffloadedViewAction(Action action)
    {
        if (_deferredViewActions.Count < MaxDeferredViewActions) _deferredViewActions.Add(action);
        _ = EnsureFullImageAsync();
    }

    private bool DeferUntilFullImage(Action action)
    {
        if (!PicMain.IsImageOffloaded) return false;
        QueueOffloadedViewAction(action);
        return true;
    }

    private Task<bool> EnsureFullImageAsync()
    {
        if (!PicMain.IsImageOffloaded) return Task.FromResult(true);
        if (_sessionPhotoPath is not { } path || _offloadedReadOptions is not { } options || Local.IsBusy)
            return Task.FromResult(false);
        if (_minimizedReload != null && _minimizedReloadCancellation is { IsCancellationRequested: false })
            return _minimizedReload;

        var cancellation = new CancellationTokenSource();
        _minimizedReloadCancellation = cancellation;
        return _minimizedReload = ReloadOffloadedImageAsync(path, options, _loadCancelTokenSrc, cancellation);
    }

    private async Task<bool> ReloadOffloadedImageAsync(string path, CodecReadOptions options,
        CancellationTokenSource? currentLoad, CancellationTokenSource cancellation)
    {
        // Yield so the caller records the in-flight task before any completion can clear it.
        await Task.Yield();
        var token = cancellation.Token;
        IgPhoto? restored = new(path);
        try
        {
            await Task.Run(() => restored.LoadAsync(options, cancellation), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            // Direct2D resources and playback must stay on the window's UI thread.
            return await InvokeAsync(() =>
            {
                if (IsDisposed || WindowState == FormWindowState.Minimized || token.IsCancellationRequested
                    || !ReferenceEquals(currentLoad, _loadCancelTokenSrc)
                    || !string.Equals(path, _sessionPhotoPath, StringComparison.OrdinalIgnoreCase) || !PicMain.IsImageOffloaded)
                    return false;

                if (restored.Error != null) throw restored.Error;
                if (restored.ImgData.Image is not { } pixels || !PicMain.TryRestoreOffloadedImage(pixels))
                    throw new IOException(Config.Language["FrmMain._MinimizedImageChanged"]);

                Local.Metadata = restored.Metadata;
                SetOwnedDisplayedPhoto(restored);
                restored = null;
                var actions = _deferredViewActions.ToArray();
                _deferredViewActions.Clear();
                foreach (var action in actions) action();
                CaptureMemoryState();
                return true;
            }, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception ex)
        {
            if (MemoryProbe.Enabled) MemoryProbe.Capture("viewer.restore-failed", new { ex.HResult, ex.Message });
            if (!IsDisposed && IsHandleCreated && !token.IsCancellationRequested)
            {
                try
                {
                    await InvokeAsync(() => PicMain.ShowMessage(ex.Message,
                        Config.Language["FrmMain._MinimizedImageRestoreError"], Config.InAppMessageDuration), token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
            }
            return false;
        }
        finally
        {
            restored?.Dispose();
            try
            {
                if (!IsDisposed && IsHandleCreated)
                    await InvokeAsync(() =>
                    {
                        if (ReferenceEquals(_minimizedReloadCancellation, cancellation))
                        {
                            _deferredViewActions.Clear();
                            _minimizedReload = null;
                            _minimizedReloadCancellation = null;
                            if (PicMain.IsImageOffloaded) PicMain.ResetOffloadedViewportReloadRequest();
                        }
                        if (WindowState == FormWindowState.Minimized) TryOffloadMinimizedPhoto();
                    }).ConfigureAwait(false);
            }
            catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated) { }
            finally { cancellation.Dispose(); }
        }
    }
}
