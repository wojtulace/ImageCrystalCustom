// ImageCrystal custom additions, GPL-3.0-or-later.
using ImageGlass.Base;
using ImageGlass.Base.PhotoBox;
using ImageGlass.Settings;
using ImageGlass.UI;
using ImageGlass.Viewer;

namespace ImageGlass;

public partial class FrmMain
{
    private float _rememberedScrollX = 0.5f;
    private float _rememberedScrollY = 0.5f;
    private string? _scrollPositionFilePath;
    private bool _scrollPositionTrackingActive;

    private void InitializeScrollPositionTracking()
    {
        PicMain.Panning += (_, _) => SaveCurrentScrollPosition();
        PicMain.OnZoomChanged += (_, e) =>
        {
            if (!e.IsPreviewingImage && e.IsManualZoom)
                SaveCurrentScrollPosition();
        };
    }

    private static string GetScrollPositionIconName(ImageScrollPositionMode mode) => mode switch
    {
        ImageScrollPositionMode.Top => "ScrollPositionTop",
        ImageScrollPositionMode.Remember => "ScrollPositionRemember",
        _ => "ScrollPositionCenter",
    };

    private static string GetScrollPositionLabel(ImageScrollPositionMode mode)
    {
        var lang = Config.Language;
        return mode switch
        {
            ImageScrollPositionMode.Top => lang[$"{nameof(FrmMain)}.{nameof(MnuScrollPositionMode)}._Top"],
            ImageScrollPositionMode.Remember => lang[$"{nameof(FrmMain)}.{nameof(MnuScrollPositionMode)}._Remember"],
            _ => lang[$"{nameof(FrmMain)}.{nameof(MnuScrollPositionMode)}._Center"],
        };
    }

    private void SaveCurrentScrollPosition()
    {
        if (!_scrollPositionTrackingActive) return;
        if (PicMain == null || PicMain.Source == ImageSource.Null || PicMain.IsImageOffloaded) return;

        if (PicMain.TryGetNormalizedScrollPosition(out var normX, out var normY))
        {
            RecordRememberedScrollRatio(normX, normY);
        }
    }

    private void RecordRememberedScrollRatio(float? normX, float? normY)
    {
        if (normX.HasValue)
            _rememberedScrollX = Math.Clamp(normX.Value, 0f, 1f);
        if (normY.HasValue)
            _rememberedScrollY = Math.Clamp(normY.Value, 0f, 1f);
    }

    private (float X, float Y) GetRememberedScrollRatio() => (_rememberedScrollX, _rememberedScrollY);

    private (float X, float Y) ExportRememberedScrollRatio() => (_rememberedScrollX, _rememberedScrollY);

    private void ImportRememberedScrollRatio(float x, float y)
    {
        _rememberedScrollX = Math.Clamp(x, 0f, 1f);
        _rememberedScrollY = Math.Clamp(y, 0f, 1f);
    }

    private void SaveCurrentScrollPositionAndPauseTracking()
    {
        SaveCurrentScrollPosition();
        _scrollPositionTrackingActive = false;
    }

    private void RenameScrollPositionEntry(string oldPath, string newPath)
    {
        if (string.Equals(_scrollPositionFilePath, oldPath, StringComparison.OrdinalIgnoreCase))
            _scrollPositionFilePath = newPath;
    }

    private void ApplyScrollPositionForLoadedImage(string? filePath, bool isNewImage)
    {
        if (TryApplyPendingTabRestore(filePath)) return;

        _scrollPositionTrackingActive = false;
        _scrollPositionFilePath = filePath;
        if (PicMain == null || PicMain.Source == ImageSource.Null || PicMain.IsImageOffloaded) return;

        if (isNewImage)
        {
            switch (Config.ScrollPositionMode)
            {
                case ImageScrollPositionMode.Top:
                    PicMain.ScrollToTop();
                    break;

                case ImageScrollPositionMode.Remember:
                    PicMain.SetNormalizedScrollPosition(_rememberedScrollX, _rememberedScrollY);
                    break;

                default:
                    PicMain.CenterScrollPosition();
                    break;
            }
        }

        _scrollPositionTrackingActive = true;
    }

    public void IG_CycleScrollPositionMode()
    {
        var next = Config.ScrollPositionMode switch
        {
            ImageScrollPositionMode.Center => ImageScrollPositionMode.Top,
            ImageScrollPositionMode.Top => ImageScrollPositionMode.Remember,
            _ => ImageScrollPositionMode.Center,
        };

        IG_SetScrollPositionMode(next, showMessage: true);
    }

    public void IG_SetScrollPositionMode(ImageScrollPositionMode mode, bool showMessage = false)
    {
        Config.ScrollPositionMode = mode;
        UpdateScrollPositionUiState();

        if (PicMain != null && PicMain.Source != ImageSource.Null && !PicMain.IsImageOffloaded)
        {
            if (mode == ImageScrollPositionMode.Top)
            {
                PicMain.ScrollToTop();
            }
            else if (mode == ImageScrollPositionMode.Center)
            {
                PicMain.CenterScrollPosition();
            }
            else if (mode == ImageScrollPositionMode.Remember)
            {
                SaveCurrentScrollPosition();
            }
        }

        if (showMessage && PicMain != null)
        {
            var title = Config.Language[$"{Name}.{nameof(MnuScrollPositionMode)}"];
            var modeLabel = GetScrollPositionLabel(mode);
            PicMain.ShowMessage($"{title}: {modeLabel}", Config.InAppMessageDuration);
        }
    }

    private void UpdateScrollPositionUiState()
    {
        var mode = Config.ScrollPositionMode;
        var baseLabel = Config.Language[$"{Name}.{nameof(MnuScrollPositionMode)}"];
        var modeLabel = GetScrollPositionLabel(mode);
        var fullLabel = $"{baseLabel}: {modeLabel}";

        if (MnuScrollPositionMode != null)
        {
            MnuScrollPositionMode.Text = fullLabel;
            MnuScrollPositionMode.Checked = mode != ImageScrollPositionMode.Center;
        }

        var btnId = $"Btn_{nameof(MnuScrollPositionMode)}";
        if (Toolbar?.GetItem<ToolStripButton>(btnId) is ToolStripButton btn)
        {
            btn.Text = fullLabel;
            btn.Checked = mode != ImageScrollPositionMode.Center;

            if (btn.Tag is ToolbarItemTagModel tagModel)
            {
                var iconName = GetScrollPositionIconName(mode);
                if (!string.Equals(tagModel.Image, iconName, StringComparison.Ordinal))
                {
                    tagModel.Image = iconName;
                    Toolbar.RefreshButtonIcon(btnId);
                }
            }
        }
    }
}
