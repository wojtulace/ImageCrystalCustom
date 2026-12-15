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

using D2Phap.FileWatcherEx;
using DirectN;
using ImageGlass.Base;
using ImageGlass.Settings;

namespace ImageGlass;

public partial class FrmMain
{


    // File system watcher
    private FileSystemWatcherEx _fileWatcher = new();





    /// <summary>
    /// Watch a path (file or folder) for changes.
    /// </summary>
    private void StartFileWatcher(string dirPath)
    {
        // reset the watcher
        StopFileWatcher();

        if (!Config.EnableRealTimeFileUpdate) return;

        // Watch all changes of current path
        _fileWatcher.FolderPath = dirPath;

        _fileWatcher.OnCreated += FileWatcher_OnCreated;
        _fileWatcher.OnDeleted += FileWatcher_OnDeleted;
        _fileWatcher.OnChanged += FileWatcher_OnChanged;
        _fileWatcher.OnRenamed += FileWatcher_OnRenamed;

        _fileWatcher.Start();
    }


    /// <summary>
    /// Stops file watcher.
    /// </summary>
    private void StopFileWatcher()
    {
        _fileWatcher.Stop();
        _fileWatcher.OnCreated -= FileWatcher_OnCreated;
        _fileWatcher.OnDeleted -= FileWatcher_OnDeleted;
        _fileWatcher.OnChanged -= FileWatcher_OnChanged;
        _fileWatcher.OnRenamed -= FileWatcher_OnRenamed;
        _fileWatcher.Dispose();
        _fileWatcher = new()
        {
            IncludeSubdirectories = Config.EnableRecursiveLoading,
            SynchronizingObject = this,
        };
    }


    /// <summary>
    /// Disposes file watcher.
    /// </summary>
    private void DisposeFileWatcher()
    {
        StopFileWatcher();

        _fileWatcher?.Dispose();
    }



    #region File System Watcher events

    private void FileWatcher_OnRenamed(object? sender, FileChangedEvent e)
    {
        if (InvokeRequired)
        {
            Invoke(FileWatcher_OnRenamed, sender, e);
            return;
        }

        var newFilePath = e.FullPath;
        var oldFilePath = e.OldFullPath;

        var oldExt = Path.GetExtension(oldFilePath).ToLowerInvariant();
        var newExt = Path.GetExtension(newFilePath).ToLowerInvariant();

        // Only watch the supported file types
        if (!Config.FileFormats.Contains(oldExt) && !Config.FileFormats.Contains(newExt))
        {
            return;
        }

        // Get index of renamed image
        var imgIndex = Local.Images.IndexOf(oldFilePath);

        // if user changed file extension
        if (!string.Equals(oldExt, newExt, StringComparison.OrdinalIgnoreCase))
        {
            // [old] && [new]: update filename only
            if (Config.FileFormats.Contains(oldExt) && Config.FileFormats.Contains(newExt))
            {
                if (imgIndex > -1)
                {
                    RenameAction();
                }
            }
            else
            {
                // [old] && ![new]: remove from image list
                if (Config.FileFormats.Contains(oldExt))
                {
                    DoDeleteFiles(oldFilePath);
                }
                // ![old] && [new]: add to image list
                else if (Config.FileFormats.Contains(newExt))
                {
                    FileWatcher_HandleNewFileAdded(newFilePath);
                }
            }
        }
        // if user changed filename only (not extension)
        else
        {
            if (imgIndex > -1)
            {
                RenameAction();
            }
        }

        void RenameAction()
        {
            RenameSessionPhotoPath(oldFilePath, newFilePath);
            RenameScrollPositionEntry(oldFilePath, newFilePath);
            // Rename file in image list
            Local.Images.SetFileName(imgIndex, newFilePath);

            // Update status bar title
            LoadImageInfo(ImageInfoUpdateTypes.Name | ImageInfoUpdateTypes.Path);
            if (imgIndex == Local.CurrentIndex) UpdateActiveTabTitle(newFilePath);

            // Rename image in gallery
            if (imgIndex >= 0 && imgIndex < Gallery.Items.Count)
                Gallery.Items[imgIndex].Rename(newFilePath);

            // User renamed the initial file - update in case of list reload
            if (string.Equals(oldFilePath, Local.InitialInputPath, StringComparison.OrdinalIgnoreCase))
                Local.InitialInputPath = newFilePath;
        }
    }


    private void FileWatcher_OnChanged(object? sender, FileChangedEvent e)
    {
        if (Local.IsBusy) return;

        // Only watch the supported file types
        var ext = Path.GetExtension(e.FullPath).ToLowerInvariant();
        if (!Config.FileFormats.Contains(ext)) return;

        // update the viewing image
        var imgIndex = Local.Images.IndexOf(e.FullPath);

        // KBR 20180827 When downloading using Chrome, the downloaded file quickly transits
        // from ".tmp" > ".jpg.crdownload" > ".jpg". The last is a "changed" event, and the
        // final ".jpg" cannot exist in the ImageList. Fire this off to the "rename" logic
        // so the new file is correctly added. [Could it be the "created" instead?]
        if (imgIndex == -1)
        {
            Invoke(FileWatcher_OnRenamed, sender, e);
            return;
        }

        if (imgIndex == Local.CurrentIndex && string.IsNullOrEmpty(Local.ImageModifiedPath))
        {
            _ = ViewNextCancellableAsync(0, false, true);
        }

        // update thumbnail
        Gallery.Items[imgIndex].UpdateThumbnail();
    }


    private void FileWatcher_OnCreated(object? sender, FileChangedEvent e)
    {
        // Only watch the supported file types
        var ext = Path.GetExtension(e.FullPath).ToLowerInvariant();

        if (!Config.FileFormats.Contains(ext))
        {
            return;
        }

        if (Local.Images.IndexOf(e.FullPath) == -1)
        {
            FileWatcher_HandleNewFileAdded(e.FullPath);
        }
    }


    private void FileWatcher_OnDeleted(object? sender, FileChangedEvent e)
    {
        // Only watch the supported file types
        var ext = Path.GetExtension(e.FullPath).ToLowerInvariant();
        if (!Config.FileFormats.Contains(ext)) return;

        // add to queue list for deleting
        if (!IsDisposed && IsHandleCreated)
            BeginInvoke((Action)(() => DoDeleteFiles(e.FullPath)));
    }


    private void FileWatcher_HandleNewFileAdded(string filePath)
    {
        // find the index of the new image
        var newFileIndex = BHelper.SortFilePathList(
            [.. Local.Images.FilePaths, filePath],
            Config.ImageLoadingOrder,
            Config.ImageLoadingOrderType,
            Config.ShouldGroupImagesByDirectory)
            .IndexOf(i => i.Equals(filePath, StringComparison.OrdinalIgnoreCase));

        // add the new image to the list
        Local.Images.Add(filePath, newFileIndex);

        // add the new image to gallery
        if (newFileIndex < 0)
        {
            Gallery.Items.Add(filePath);
        }
        else
        {
            Gallery.Items.Insert(newFileIndex, filePath);
        }


        // update UI
        BHelper.Debounce(500, UpdateUIWhenNewFilesAdded, newFileIndex);
    }


    private void UpdateUIWhenNewFilesAdded(int newFileIndex)
    {
        UpdateCurrentIndex(Local.Images.GetFilePath(Local.CurrentIndex));

        // file count has changed - update title bar
        LoadImageInfo(ImageInfoUpdateTypes.ListCount);

        Gallery.Refresh();

        // display the file just added
        if (Config.ShouldAutoOpenNewAddedImage)
        {
            Local.CurrentIndex = newFileIndex;
            _ = ViewNextCancellableAsync(0);
        }
    }





    /// <summary>
    /// Proceeds deleting file in memory.
    /// </summary>
    private void DoDeleteFiles(string filePath)
    {
        if (InvokeRequired)
        {
            Invoke(DoDeleteFiles, filePath);
            return;
        }

        // Get index of deleted image
        var imgIndex = Local.Images.IndexOf(filePath);
        if (imgIndex < 0) return;


        var wasCurrent = imgIndex == Local.CurrentIndex;
        // delete image list
        Local.Images.Remove(imgIndex);
        if (imgIndex < Local.CurrentIndex) Local.CurrentIndex--;
        Local.CurrentIndex = Math.Min(Local.CurrentIndex, Local.Images.Length - 1);

        // delete thumbnail list
        if (imgIndex >= 0 && imgIndex < Gallery.Items.Count)
            Gallery.Items.RemoveAt(imgIndex);

        // change the viewing image to memory data mode
        if (wasCurrent) _ = ViewNextCancellableAsync(0);

        // If user deletes the initially loaded image, use the path instead, in case
        // of list re-load.
        if (string.Equals(filePath, Local.InitialInputPath, StringComparison.OrdinalIgnoreCase))
            Local.InitialInputPath = Path.GetDirectoryName(filePath) ?? string.Empty;

        // file count has changed - update title bar
        LoadImageInfo(ImageInfoUpdateTypes.ListCount);
    }

    #endregion

}
