# ImageCrystal 9.9.0

Minimizing an eligible large JPEG or PNG now releases the full-resolution CPU image and GPU texture, including for zoomed and panned views. The window keeps the pixels you were viewing. Restore it to see the same view immediately. The first zoom, pan, or action that needs the original pixels reloads the file in the background and may take longer. There is no inactivity timer or polling.

**Save photo session** now reads each window's last displayed path from shared memory. It can include minimized or temporarily stalled windows without waiting for them to respond. Use 9.9 in every window you want to include. [Photo session guide](PHOTO-SESSIONS.md)

The portable build runs on Windows x64. Extract the complete archive and run `ImageCrystal.exe`. WebView2 is required for graphical Settings, About, and the optional WebView2 SVG renderer.

ImageCrystal is an independent continuation of ImageGlass 9.6.1.807. It is distributed under GNU GPL v3, and retains the original licensing grants and third-party notices.
