// ImageCrystal, copyright (C) 2026 xenon. SPDX-License-Identifier: GPL-3.0-or-later
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace ImageGlass.Base.Services;

public sealed record PhotoSessionCapture(string[] Paths, string[] Warnings);

/// <summary>Publish the last displayed file on changes. A reader never calls the viewer.</summary>
public sealed unsafe class PhotoSessionEndpoint : IDisposable
{
    private const uint PageReadWrite = 4;
    private const uint MapWrite = 2;
    private const uint MapRead = 4;
    private const int MaxPathChars = 32767;
    private const int SlotBytes = sizeof(int) + MaxPathChars * sizeof(char) + sizeof(char);
    private const int ViewBytes = sizeof(int) + 2 * SlotBytes;
    private readonly object _gate = new();
    private readonly SafeFileHandle? _mapping;
    private nint _view;
    private static readonly string UserSid = GetUserSid();

    private static string GetUserSid()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return identity.User!.Value;
    }

    private static string MappingName(Process process) =>
        $@"Local\ImageCrystal.PhotoSession.v2.{UserSid}.{process.Id}.{process.StartTime.ToUniversalTime().Ticks}";

    public PhotoSessionEndpoint()
    {
        try
        {
            using var process = Process.GetCurrentProcess();
            if (!ConvertStringSecurityDescriptorToSecurityDescriptor($"D:P(A;;GA;;;{UserSid})", 1, out var descriptor, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error());

            try
            {
                var security = new SecurityAttributes
                {
                    Length = (uint)Marshal.SizeOf<SecurityAttributes>(),
                    Descriptor = descriptor,
                };
                _mapping = CreateFileMapping(new nint(-1), ref security, PageReadWrite, 0, ViewBytes, MappingName(process));
            }
            finally { LocalFree(descriptor); }

            if (_mapping.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            _view = MapViewOfFile(_mapping, MapWrite, 0, 0, ViewBytes);
            if (_view == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
            _mapping?.Dispose();
            Debug.WriteLine($"Photo session record unavailable: {ex.Message}");
        }
    }

    public void Update(string? path)
    {
        if (path is { Length: > MaxPathChars }) return;
        lock (_gate)
        {
            if (_view == 0) return;
            ref var published = ref *(int*)_view;
            var next = unchecked(Volatile.Read(ref published) + 1);
            var slot = Slot(_view, next);
            *(int*)slot = path?.Length ?? 0;
            path.AsSpan().CopyTo(new Span<char>((void*)(slot + sizeof(int)), MaxPathChars));
            // Publish only after the entire inactive slot is ready.
            Interlocked.Exchange(ref published, next);
        }
    }

    private static nint Slot(nint view, int sequence) => view + sizeof(int) + (sequence & 1) * SlotBytes;

    public static string? ReadPath(int processId)
    {
        using var process = Process.GetProcessById(processId);
        using var mapping = OpenFileMapping(MapRead, false, MappingName(process));
        if (mapping.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());

        var view = MapViewOfFile(mapping, MapRead, 0, 0, ViewBytes);
        if (view == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            for (var attempt = 0; attempt < 4; attempt++)
            {
                var before = Volatile.Read(ref *(int*)view);
                var slot = Slot(view, before);
                var length = *(int*)slot;
                if (length is < 0 or > MaxPathChars) continue;
                var path = length == 0 ? null : new string((char*)(slot + sizeof(int)), 0, length);
                Thread.MemoryBarrier();
                if (before != Volatile.Read(ref *(int*)view)) continue;
                if (path != null && !Path.IsPathFullyQualified(path))
                    throw new IOException("The saved photo path is not absolute.");
                return path;
            }
            throw new IOException("The viewer changed photos during the snapshot.");
        }
        finally { UnmapViewOfFile(view); }
    }

    public static int[] GetViewerProcessIds()
    {
        using var current = Process.GetCurrentProcess();
        var ids = new List<int>();
        foreach (var process in Process.GetProcessesByName("ImageCrystal"))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId == current.SessionId) ids.Add(process.Id);
                }
                catch (InvalidOperationException) { } // Closed during enumeration.
                catch (Win32Exception) { }
            }
        }
        return ids.ToArray();
    }

    public static Task<PhotoSessionCapture> CaptureAsync(IEnumerable<int> processIds,
        CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        foreach (var id in processIds.Distinct())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (ReadPath(id) is { } path) paths.Add(path);
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException
                or Win32Exception or UnauthorizedAccessException or IOException)
            {
                warnings.Add($"ImageCrystal process {id}: {ex.Message}");
            }
        }
        return new PhotoSessionCapture(paths.Order(StringComparer.CurrentCultureIgnoreCase).ToArray(), warnings.ToArray());
    }, cancellationToken);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_view != 0)
            {
                UnmapViewOfFile(_view);
                _view = 0;
            }
            _mapping?.Dispose();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public uint Length;
        public nint Descriptor;
        public int InheritHandle;
    }

    [DllImport("advapi32.dll", EntryPoint = "ConvertStringSecurityDescriptorToSecurityDescriptorW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptor(string text, uint revision, out nint descriptor, out uint size);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileMappingW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileMapping(nint file, ref SecurityAttributes security, uint protection, uint high, uint low, string name);

    [DllImport("kernel32.dll", EntryPoint = "OpenFileMappingW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle OpenFileMapping(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint MapViewOfFile(SafeFileHandle mapping, uint access, uint offsetHigh, uint offsetLow, nuint bytes);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnmapViewOfFile(nint view);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
