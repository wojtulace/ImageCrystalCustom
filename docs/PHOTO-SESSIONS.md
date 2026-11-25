# Photo sessions

Available in ImageCrystal 9.8. Right-click any photo and choose **Save photo session**, just above **Exit**, or use **File → Save photo session**.

The command collects the currently displayed file from every ImageCrystal window for your Windows user in the current Windows session, including minimized windows. It creates Windows shortcuts, not copies of the photos. Navigation and dropped replacements are reflected; process launch arguments are not used.

## Saved layout

The fixed root is `%USERPROFILE%\Documents\ImageCrystal Sessions`. This is the literal Documents directory under your user profile, even if Windows' Documents known folder has been redirected elsewhere.

```text
ImageCrystal Sessions/
  2026-10-21 22-35-08 - 43 Photos/
    0 - paths.txt
    beach.lnk
    portrait.lnk
    portrait (2).lnk
```

The timestamp uses local time and `yyyy-MM-dd HH-mm-ss`. The count is the number of unique captured file paths, including paths whose files have since disappeared. Case-insensitive duplicate paths are included once, sorted like the organizer script. Shortcut names drop the image extension and use `(2)`, `(3)`, etc. when necessary. Repeated or concurrent saves in the same second create separate numbered session folders.

`0 - paths.txt` contains the absolute original paths as UTF-8 text. Reports are created only when needed:

- `0 - missing-files.txt`: paths retained in the manifest whose files are missing or inaccessible; no shortcut is created for them.
- `0 - shortcut-errors.txt`: paths for which Windows could not write a shortcut, with the error.
- `0 - capture-errors.txt`: windows whose photo records could not be read.

The completion dialog shows the number of shortcuts and paths and offers **Open folder**. If nothing has a saved file path, no session folder is created. Unsaved clipboard images and empty/unloaded/error windows are excluded. Photos themselves are never copied, renamed or modified. Shortcuts target the original files, so moving/deleting those files later can break them.

## Scope and resource use

Use 9.9 or a later compatible version in all participating windows. The shared memory protocol introduced in 9.9 reports older ImageCrystal windows as unavailable. While a replacement loads, the record retains the last displayed photo. A window still loading its first photo has no path to save.

Each viewer publishes its path to a small Windows shared memory record restricted to the same user and session. The viewer updates the record when the displayed file changes. Saving reads the latest committed path without asking the other viewer to respond or reload image pixels. No polling or periodic disk writes are needed. Shell shortcut writing uses a temporary STA thread and releases COM objects when finished. Saving again from a different window creates a separate session. Repeated clicks in the same window are ignored until its save finishes.

Sessions contain personal absolute paths. They stay local and are not uploaded automatically. No original organizer config or script is modified or required.
