// ImageCrystal, copyright (C) 2026 xenon. SPDX-License-Identifier: GPL-3.0-or-later
using ImageGlass.Base;
using ImageGlass.Base.Services;
using ImageGlass.Settings;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace ImageGlass;

public partial class FrmMain
{
    private PhotoSessionEndpoint? _photoSessionEndpoint;
    private readonly CancellationTokenSource _photoSessionCancellation = new();
    private string? _sessionPhotoPath;
    private bool _savingPhotoSession;
    private bool _restoringPhotoSession;
    private int _photoSessionsDisposed;

    private void InitializePhotoSessions()
    {
        _photoSessionEndpoint = new();
        Disposed += (_, _) =>
        {
            if (Interlocked.Exchange(ref _photoSessionsDisposed, 1) != 0) return;
            _photoSessionCancellation.Cancel();
            _photoSessionEndpoint.Dispose();
            _photoSessionCancellation.Dispose();
        };
    }

    private void SetSessionPhotoPath(string? path)
    {
        if (!string.Equals(_sessionPhotoPath, path, StringComparison.OrdinalIgnoreCase))
            _minimizedReloadCancellation?.Cancel();
        _sessionPhotoPath = path;
        _photoSessionEndpoint?.Update(path);
    }

    private void RenameSessionPhotoPath(string oldPath, string newPath)
    {
        if (string.Equals(_sessionPhotoPath, oldPath, StringComparison.OrdinalIgnoreCase))
            SetSessionPhotoPath(newPath);
    }

    private async void MnuSavePhotoSession_Click(object? sender, EventArgs e)
    {
        if (_savingPhotoSession) return;
        _savingPhotoSession = true;
        MnuSavePhotoSession.Enabled = false;
        var token = _photoSessionCancellation.Token;
        var lang = Config.Language;
        var key = $"{Name}.{nameof(MnuSavePhotoSession)}";
        try
        {
            Config.ReloadPhotoPreferences();
            var root = Config.PhotoSessionFolder;
            var capture = await PhotoSessionEndpoint.CaptureAsync(
                PhotoSessionEndpoint.GetViewerProcessIds(), token);
            token.ThrowIfCancellationRequested();
            if (capture.Paths.Length == 0)
            {
                Config.ShowInfo(this, lang[$"{key}._Empty"], lang[key],
                    details: string.Join(Environment.NewLine, capture.Warnings));
                return;
            }
            var saved = await PhotoSessionWriter.SaveAsync(capture, root, cancellationToken: token);
            if (IsDisposed || token.IsCancellationRequested) return;
            var partial = saved.MissingCount + saved.ShortcutErrorCount + saved.CaptureWarningCount > 0;
            using var popup = new Popup
            {
                Title = lang[key],
                Heading = string.Format(lang[$"{key}._Saved"], saved.ShortcutCount, saved.PathCount),
                Description = saved.Directory,
                ShowTextInput = false,
                Note = partial ? string.Format(lang[$"{key}._Partial"], saved.MissingCount,
                    saved.ShortcutErrorCount, saved.CaptureWarningCount) : "",
                NoteStatusType = partial ? ColorStatusType.Warning : ColorStatusType.Neutral,
                ShowAcceptButton = true, AcceptButtonText = lang[$"{key}._OpenFolder"],
                ShowCancelButton = true, CancelButtonText = lang["_._Close"],
                TopMost = TopMost,
            };
            if ((PopupExitResult)popup.ShowDialog(this) == PopupExitResult.OK)
            {
                using var explorer = Process.Start(new ProcessStartInfo(saved.Directory) { UseShellExecute = true });
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            if (!IsDisposed) Config.ShowError(this, ex.Message, lang[key]);
        }
        finally
        {
            _savingPhotoSession = false;
            if (!IsDisposed) MnuSavePhotoSession.Enabled = true;
        }
    }

    private async void MnuRestorePhotoSession_Click(object? sender, EventArgs e)
    {
        if (_restoringPhotoSession) return;
        var lang = Config.Language;
        var key = $"{Name}.{nameof(MnuRestorePhotoSession)}";
        if (!Config.EnableMultiInstances)
        {
            Config.ShowInfo(this, lang[$"{key}._EnableMultipleWindows"], lang[key]);
            return;
        }

        _restoringPhotoSession = true;
        MnuRestorePhotoSession.Enabled = false;
        var token = _photoSessionCancellation.Token;
        try
        {
            Config.ReloadPhotoPreferences();
            var root = PhotoSessionWriter.ResolveRoot(Config.PhotoSessionFolder);
            using var picker = new FolderBrowserDialog
            {
                Description = lang[$"{key}._SelectFolder"],
                UseDescriptionForTitle = true,
                InitialDirectory = Directory.Exists(root) ? root : Path.GetDirectoryName(root) ?? "",
                ShowNewFolderButton = false,
            };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            var selected = picker.SelectedPath;
            var executable = Application.ExecutablePath;
            var (opened, skipped) = await Task.Run(() => RestorePhotoSessionAsync(selected, executable, token), token);
            if (IsDisposed || token.IsCancellationRequested) return;
            if (opened == 0 || skipped.Length > 0)
            {
                var message = opened == 0 ? lang[$"{key}._Empty"] : string.Format(lang[$"{key}._Partial"], opened, skipped.Length);
                Config.ShowInfo(this, message, lang[key], details: string.Join(Environment.NewLine, skipped));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (FileNotFoundException)
        {
            if (!IsDisposed) Config.ShowInfo(this, lang[$"{key}._MissingManifest"], lang[key]);
        }
        catch (Exception ex)
        {
            if (!IsDisposed) Config.ShowError(this, ex.Message, lang[key]);
        }
        finally
        {
            _restoringPhotoSession = false;
            if (!IsDisposed) MnuRestorePhotoSession.Enabled = true;
        }
    }

    private static async Task<(int Opened, string[] Skipped)> RestorePhotoSessionAsync(string directory,
        string executable, CancellationToken token)
    {
        var session = PhotoSessionManifest.Read(directory, token);
        var skipped = new List<string>(session.Skipped);
        var opened = 0;
        foreach (var path in session.Paths)
        {
            token.ThrowIfCancellationRequested();
            var launch = new ProcessStartInfo(executable) { UseShellExecute = false };
            launch.ArgumentList.Add($"{Const.CONFIG_CMD_PREFIX}{nameof(Config.EnableMultiInstances)}=true");
            launch.ArgumentList.Add(path);
            try
            {
                using var process = Process.Start(launch);
                if (process == null) skipped.Add(path);
                else opened++;
            }
            catch (Win32Exception ex) { skipped.Add($"{path}\t{ex.Message}"); }

            // Stagger startup when the saved session contains many large photos.
            if (path != session.Paths[^1]) await Task.Delay(125, token).ConfigureAwait(false);
        }
        return (opened, [.. skipped]);
    }
}
