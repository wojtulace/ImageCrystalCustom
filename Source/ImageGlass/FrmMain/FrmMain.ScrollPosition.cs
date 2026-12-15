// ImageCrystal custom additions, GPL-3.0-or-later.
using ImageGlass.Base;
using ImageGlass.Base.PhotoBox;
using ImageGlass.Settings;
using ImageGlass.UI;
using ImageGlass.Viewer;

namespace ImageGlass;

public partial class FrmMain
{
    private const int MaxSavedScrollPositions = 500;
    private readonly record struct ScrollPositionSnapshot(PointF Position, float ZoomFactor, bool WasManualZoom);
    private readonly Dictionary<string, (ScrollPositionSnapshot Snapshot, LinkedListNode<string> Node)> _savedScrollPositions = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _scrollPositionOrder = new();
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
        if (!_scrollPositionTrackingActive || string.IsNullOrEmpty(_scrollPositionFilePath)) return;
        if (PicMain == null || PicMain.Source == ImageSource.Null || PicMain.IsImageOffloaded) return;

        var snapshot = new ScrollPositionSnapshot(
            PicMain.GetScrollPosition(),
            PicMain.ZoomFactor,
            PicMain.IsManualZoom);
        RecordScrollPosition(_scrollPositionFilePath, snapshot);
    }

    private void SaveCurrentScrollPositionAndPauseTracking()
    {
        SaveCurrentScrollPosition();
        _scrollPositionTrackingActive = false;
    }

    private void RecordScrollPosition(string filePath, ScrollPositionSnapshot snapshot)
    {
        if (string.IsNullOrEmpty(filePath)) return;

        if (_savedScrollPositions.TryGetValue(filePath, out var existing))
        {
            _scrollPositionOrder.Remove(existing.Node);
            _scrollPositionOrder.AddFirst(existing.Node);
            _savedScrollPositions[filePath] = (snapshot, existing.Node);
            return;
        }

        if (_savedScrollPositions.Count >= MaxSavedScrollPositions && _scrollPositionOrder.Last is { } oldest)
        {
            _scrollPositionOrder.RemoveLast();
            _savedScrollPositions.Remove(oldest.Value);
        }

        var node = _scrollPositionOrder.AddFirst(filePath);
        _savedScrollPositions[filePath] = (snapshot, node);
    }

    private bool TryGetSavedScrollPosition(string filePath, out ScrollPositionSnapshot snapshot)
    {
        if (_savedScrollPositions.TryGetValue(filePath, out var entry))
        {
            snapshot = entry.Snapshot;
            return true;
        }

        snapshot = default;
        return false;
    }

    private void RenameScrollPositionEntry(string oldPath, string newPath)
    {
        if (string.Equals(_scrollPositionFilePath, oldPath, StringComparison.OrdinalIgnoreCase))
            _scrollPositionFilePath = newPath;

        if (_savedScrollPositions.Remove(oldPath, out var entry))
        {
            _scrollPositionOrder.Remove(entry.Node);
            RecordScrollPosition(newPath, entry.Snapshot);
        }
    }

    private void ApplyScrollPositionForLoadedImage(string? filePath, bool isNewImage)
    {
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
                    if (!string.IsNullOrEmpty(filePath) && TryGetSavedScrollPosition(filePath, out var saved))
                    {
                        if (SessionZoomMode != ZoomMode.LockZoom
                            && saved.WasManualZoom && saved.ZoomFactor > 0f
                            && !PicMain.CanPanVertical && !PicMain.CanPanHorizontal
                            && (saved.Position.X > 0.5f || saved.Position.Y > 0.5f))
                        {
                            PicMain.SetZoomFactor(saved.ZoomFactor, isManualZoom: true);
                        }
                        PicMain.SetScrollPosition(saved.Position.X, saved.Position.Y);
                    }
                    else
                    {
                        PicMain.CenterScrollPosition();
                    }
                    break;

                default:
                    PicMain.CenterScrollPosition();
                    break;
            }
        }

        _scrollPositionTrackingActive = !string.IsNullOrEmpty(filePath);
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
