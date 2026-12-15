// ImageCrystal custom additions, GPL-3.0-or-later.
using System.Buffers.Binary;
using System.Security.Principal;
using System.Text;

namespace ImageGlass.Base.WinApi;

/// <summary>
/// Parses Windows Recycle Bin ($I/$R) entries and restores recycled files without Shell UI popups.
/// </summary>
public static class RecycleBinApi
{
    private const long HeaderVersionVista = 1;
    private const long HeaderVersionWin10 = 2;
    private const int VistaHeaderMinBytes = 24 + 520;
    private const int Win10HeaderPrefixBytes = 28;

    /// <summary>
    /// Parses a Windows Recycle Bin $I metadata header.
    /// </summary>
    public static bool TryParseRecycleBinHeader(ReadOnlySpan<byte> data, out string originalPath, out DateTime deletedUtc)
    {
        originalPath = string.Empty;
        deletedUtc = DateTime.MinValue;

        if (data.Length < Win10HeaderPrefixBytes) return false;

        var version = BinaryPrimitives.ReadInt64LittleEndian(data[0..8]);
        var fileTime = BinaryPrimitives.ReadInt64LittleEndian(data[16..24]);
        try
        {
            deletedUtc = DateTime.FromFileTimeUtc(fileTime);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        if (version == HeaderVersionWin10)
        {
            var charCount = BinaryPrimitives.ReadInt32LittleEndian(data[24..28]);
            if (charCount <= 0 || charCount > 32768) return false;

            var byteCount = charCount * 2;
            if (data.Length < Win10HeaderPrefixBytes + byteCount) return false;

            var pathSpan = data.Slice(Win10HeaderPrefixBytes, byteCount);
            originalPath = Encoding.Unicode.GetString(pathSpan).TrimEnd('\0');
            return !string.IsNullOrWhiteSpace(originalPath);
        }

        if (version == HeaderVersionVista)
        {
            if (data.Length < VistaHeaderMinBytes) return false;

            var pathSpan = data.Slice(24, 520);
            var raw = Encoding.Unicode.GetString(pathSpan);
            var nullIndex = raw.IndexOf('\0');
            originalPath = nullIndex >= 0 ? raw[..nullIndex] : raw;
            return !string.IsNullOrWhiteSpace(originalPath);
        }

        return false;
    }

    /// <summary>
    /// Restores the most recently recycled copy of <paramref name="originalFilePath"/> from the current user's Recycle Bin.
    /// </summary>
    public static bool TryRestoreFromRecycleBin(string originalFilePath, DateTime? deletedAfterUtc, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(originalFilePath))
        {
            error = "Original file path is empty.";
            return false;
        }

        string fullPath;
        try { fullPath = Path.GetFullPath(originalFilePath); }
        catch (Exception ex) { error = ex.Message; return false; }

        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(root))
        {
            error = "Cannot determine drive root for the deleted file.";
            return false;
        }

        string? userSid;
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            userSid = identity.User?.Value;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        if (string.IsNullOrWhiteSpace(userSid))
        {
            error = "Cannot determine the current Windows user SID.";
            return false;
        }

        var recycleBinDir = Path.Combine(root, "$Recycle.Bin", userSid);
        return TryRestoreFromDirectory(recycleBinDir, fullPath, deletedAfterUtc, out error);
    }

    /// <summary>
    /// Restores a matching $I/$R pair from a specific Recycle Bin directory (also used by automated tests).
    /// </summary>
    public static bool TryRestoreFromDirectory(string recycleBinDirectory, string originalFilePath, DateTime? deletedAfterUtc, out string? error)
    {
        error = null;
        string fullTargetPath;
        try { fullTargetPath = Path.GetFullPath(originalFilePath); }
        catch (Exception ex) { error = ex.Message; return false; }

        if (File.Exists(fullTargetPath))
        {
            error = $"A file already exists at '{fullTargetPath}'.";
            return false;
        }

        if (!Directory.Exists(recycleBinDirectory))
        {
            error = "The Recycle Bin folder for this drive was not found.";
            return false;
        }

        string? bestIFile = null;
        string? bestRFile = null;
        var bestDeletedUtc = DateTime.MinValue;
        var minAllowedUtc = deletedAfterUtc?.AddSeconds(-5) ?? DateTime.MinValue;

        try
        {
            foreach (var iFile in Directory.EnumerateFiles(recycleBinDirectory, "$I*"))
            {
                var fileName = Path.GetFileName(iFile);
                if (fileName.Length < 3 || !fileName.StartsWith("$I", StringComparison.OrdinalIgnoreCase))
                    continue;

                byte[] bytes;
                try
                {
                    var info = new FileInfo(iFile);
                    if (!info.Exists || info.Length < Win10HeaderPrefixBytes || info.Length > 65536)
                        continue;
                    bytes = File.ReadAllBytes(iFile);
                }
                catch { continue; }

                if (!TryParseRecycleBinHeader(bytes, out var parsedPath, out var deletedUtc))
                    continue;

                if (!string.Equals(parsedPath, fullTargetPath, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (deletedUtc < minAllowedUtc)
                    continue;

                var rFile = Path.Combine(recycleBinDirectory, "$R" + fileName[2..]);
                if (!File.Exists(rFile))
                    continue;

                if (bestRFile == null || deletedUtc >= bestDeletedUtc)
                {
                    bestIFile = iFile;
                    bestRFile = rFile;
                    bestDeletedUtc = deletedUtc;
                }
            }
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }

        if (bestRFile == null || bestIFile == null)
        {
            error = "The deleted file could not be found in the Recycle Bin.";
            return false;
        }

        try
        {
            if (Path.GetDirectoryName(fullTargetPath) is { Length: > 0 } parentDir)
                Directory.CreateDirectory(parentDir);

            File.Move(bestRFile, fullTargetPath);
            try { File.Delete(bestIFile); } catch { }
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
