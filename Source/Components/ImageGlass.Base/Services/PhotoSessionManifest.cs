// ImageCrystal, copyright (C) 2026 xenon. SPDX-License-Identifier: GPL-3.0-or-later
using System.IO;
using System.Threading;

namespace ImageGlass.Base.Services;

public sealed record PhotoSessionFiles(string[] Paths, string[] Skipped);

public static class PhotoSessionManifest
{
    public const string FileName = "0 - paths.txt";

    public static PhotoSessionFiles Read(string sessionDirectory, CancellationToken cancellationToken = default)
    {
        var paths = new List<string>();
        var skipped = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in File.ReadLines(Path.Combine(sessionDirectory, FileName)))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (!Path.IsPathFullyQualified(path)) { skipped.Add(path); continue; }

            string fullPath;
            try { fullPath = Path.GetFullPath(path); }
            catch (ArgumentException) { skipped.Add(path); continue; }
            if (!seen.Add(fullPath)) continue;
            if (File.Exists(fullPath)) paths.Add(fullPath);
            else skipped.Add(path);
        }

        return new([.. paths], [.. skipped]);
    }
}
