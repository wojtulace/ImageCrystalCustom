// ImageCrystal custom additions, GPL-3.0-or-later.
using ImageGlass.Base;
using ImageGlass.Base.WinApi;
using ImageGlass.Settings;

namespace ImageGlass;

public partial class FrmMain
{
    private const int MaxUndoHistory = 50;
    private readonly LinkedList<UndoableFileAction> _undoHistory = new();

    private abstract record UndoableFileAction;
    private sealed record UndoDeleteAction(string OriginalFilePath, int OriginalIndex, DateTime DeletedAtUtc) : UndoableFileAction;
    private sealed record UndoRenameAction(string OldFilePath, string NewFilePath) : UndoableFileAction;

    internal bool HasUndoActions => _undoHistory.Count > 0;

    private LinkedList<UndoableFileAction> ExportUndoHistory() => new(_undoHistory);

    private void ImportUndoHistory(IEnumerable<UndoableFileAction>? actions)
    {
        _undoHistory.Clear();
        if (actions == null) return;
        foreach (var action in actions)
        {
            _undoHistory.AddLast(action);
        }
    }

    private void PushUndoAction(UndoableFileAction action)
    {
        _undoHistory.AddFirst(action);
        while (_undoHistory.Count > MaxUndoHistory)
            _undoHistory.RemoveLast();
    }

    internal void RecordUndoDelete(string filePath, int originalIndex)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        PushUndoAction(new UndoDeleteAction(filePath, originalIndex, DateTime.UtcNow));
    }

    internal void RecordUndoRename(string oldFilePath, string newFilePath)
    {
        if (string.IsNullOrWhiteSpace(oldFilePath) || string.IsNullOrWhiteSpace(newFilePath)) return;
        PushUndoAction(new UndoRenameAction(oldFilePath, newFilePath));
    }

    /// <summary>
    /// Undoes the most recent file rename or Recycle Bin deletion performed in this window.
    /// </summary>
    public void IG_Undo()
    {
        if (Local.IsBusy) return;

        var lang = Config.Language;
        var key = $"{Name}.{nameof(MnuUndo)}";

        if (_undoHistory.First is not { } node)
        {
            PicMain.ShowMessage(lang[$"{key}._NothingToUndo"], Config.InAppMessageDuration);
            return;
        }

        _undoHistory.RemoveFirst();
        var action = node.Value;

        if (action is UndoRenameAction rename)
        {
            ExecuteUndoRename(rename, key);
        }
        else if (action is UndoDeleteAction deletion)
        {
            ExecuteUndoDelete(deletion, key);
        }
    }

    private void ExecuteUndoRename(UndoRenameAction action, string langKey)
    {
        var lang = Config.Language;
        var title = lang[langKey];

        if (!File.Exists(action.NewFilePath))
        {
            PicMain.ShowMessage(
                string.Format(lang[$"{langKey}._FileNotFound"], Path.GetFileName(action.NewFilePath)),
                Config.InAppMessageDuration);
            return;
        }

        var isCaseOnlyChange = string.Equals(action.OldFilePath, action.NewFilePath, StringComparison.OrdinalIgnoreCase);
        if (!isCaseOnlyChange && File.Exists(action.OldFilePath))
        {
            PicMain.ShowMessage(
                string.Format(lang[$"{langKey}._TargetExists"], Path.GetFileName(action.OldFilePath)),
                Config.InAppMessageDuration);
            return;
        }

        Local.IsBusy = true;
        try
        {
            if (isCaseOnlyChange)
            {
                var tempPath = action.NewFilePath + ".ic_undo_tmp";
                File.Move(action.NewFilePath, tempPath);
                File.Move(tempPath, action.OldFilePath);
            }
            else
            {
                File.Move(action.NewFilePath, action.OldFilePath);
            }

            RenameSessionPhotoPath(action.NewFilePath, action.OldFilePath);
            RenameScrollPositionEntry(action.NewFilePath, action.OldFilePath);

            var imgIndex = Local.Images.IndexOf(action.NewFilePath);
            if (imgIndex >= 0)
            {
                Local.Images.SetFileName(imgIndex, action.OldFilePath);
                if (imgIndex < Gallery.Items.Count)
                    Gallery.Items[imgIndex].Rename(action.OldFilePath);

                if (string.Equals(action.NewFilePath, Local.InitialInputPath, StringComparison.OrdinalIgnoreCase))
                    Local.InitialInputPath = action.OldFilePath;

                if (imgIndex == Local.CurrentIndex)
                {
                    LoadImageInfo(ImageInfoUpdateTypes.Name | ImageInfoUpdateTypes.Path);
                    UpdateActiveTabTitle(action.OldFilePath);
                }
                else
                {
                    Local.CurrentIndex = imgIndex;
                    _ = ViewNextCancellableAsync(0);
                }
            }

            PicMain.ShowMessage(
                string.Format(lang[$"{langKey}._RenameUndone"], Path.GetFileName(action.OldFilePath)),
                Config.InAppMessageDuration);
        }
        catch (Exception ex)
        {
            Config.ShowError(this, ex.Message, title);
        }
        finally
        {
            Local.IsBusy = false;
        }
    }

    private void ExecuteUndoDelete(UndoDeleteAction action, string langKey)
    {
        var lang = Config.Language;

        Local.IsBusy = true;
        try
        {
            if (!RecycleBinApi.TryRestoreFromRecycleBin(action.OriginalFilePath, action.DeletedAtUtc, out var error))
            {
                PicMain.ShowMessage(
                    error ?? lang[$"{langKey}._DeleteRestoreFailed"],
                    Config.InAppMessageDuration);
                return;
            }

            var restoredIndex = Local.Images.IndexOf(action.OriginalFilePath);
            if (restoredIndex < 0)
            {
                var insertIndex = Math.Clamp(action.OriginalIndex, 0, Local.Images.Length);
                Local.Images.Add(action.OriginalFilePath, insertIndex);
                if (insertIndex <= Gallery.Items.Count)
                    Gallery.Items.Insert(insertIndex, action.OriginalFilePath);
                else
                    Gallery.Items.Add(action.OriginalFilePath);

                restoredIndex = insertIndex;
            }

            Local.CurrentIndex = restoredIndex;
            LoadImageInfo(ImageInfoUpdateTypes.ListCount);
            _ = ViewNextCancellableAsync(0, isSkipCache: true);

            PicMain.ShowMessage(
                string.Format(lang[$"{langKey}._DeleteRestored"], Path.GetFileName(action.OriginalFilePath)),
                Config.InAppMessageDuration);
        }
        catch (Exception ex)
        {
            Config.ShowError(this, ex.Message, lang[langKey]);
        }
        finally
        {
            Local.IsBusy = false;
        }
    }
}
