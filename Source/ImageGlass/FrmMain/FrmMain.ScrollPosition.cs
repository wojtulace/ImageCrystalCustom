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
    private readonly Dictionary<string, (PointF Position, LinkedListNode<string> Node)> _savedScrollPositions = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _scrollPositionOrder = new();
    private string? _scrollPositionFilePath;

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
        if (string.IsNullOrEmpty(_scrollPositionFilePath)) return;
        if (PicMain == null || PicMain.Source == ImageSource.Null || PicMain.IsImageOffloaded) return;

        RecordScrollPosition(_scrollPositionFilePath, PicMain.GetScrollPosition());
    }

    private void RecordScrollPosition(string filePath, PointF position)
    {
        if (string.IsNullOrEmpty(filePath)) return;

        if (_savedScrollPositions.TryGetValue(filePath, out var existing))
        {
            _scrollPositionOrder.Remove(existing.Node);
            _scrollPositionOrder.AddFirst(existing.Node);
            _savedScrollPositions[filePath] = (position, existing.Node);
            return;
        }

        if (_savedScrollPositions.Count >= MaxSavedScrollPositions && _scrollPositionOrder.Last is { } oldest)
        {
            _scrollPositionOrder.RemoveLast();
            _savedScrollPositions.Remove(oldest.Value);
        }

        var node = _scrollPositionOrder.AddFirst(filePath);
        _savedScrollPositions[filePath] = (position, node);
    }

    private bool TryGetSavedScrollPosition(string filePath, out PointF position)
    {
        if (_savedScrollPositions.TryGetValue(filePath, out var entry))
        {
            position = entry.Position;
            return true;
        }

        position = default;
        return false;
    }

    private void RenameScrollPositionEntry(string oldPath, string newPath)
    {
        if (string.Equals(_scrollPositionFilePath, oldPath, StringComparison.OrdinalIgnoreCase))
            _scrollPositionFilePath = newPath;

        if (_savedScrollPositions.Remove(oldPath, out var entry))
        {
            _scrollPositionOrder.Remove(entry.Node);
            RecordScrollPosition(newPath, entry.Position);
        }
    }

    private void ApplyScrollPositionForLoadedImage(string? filePath, bool isNewImage)
    {
        _scrollPositionFilePath = filePath;
        if (!isNewImage || PicMain == null || PicMain.Source == ImageSource.Null || PicMain.IsImageOffloaded) return;

        switch (Config.ScrollPositionMode)
        {
            case ImageScrollPositionMode.Top:
                PicMain.ScrollToTop();
                break;

            case ImageScrollPositionMode.Remember:
                if (!string.IsNullOrEmpty(filePath) && TryGetSavedScrollPosition(filePath, out var saved))
                {
                    PicMain.SetScrollPosition(saved.X, saved.Y);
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
