using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FolderTrail;

internal static class ShellIcons
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFO { public nint Icon; public int Index; public uint Attributes; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName; }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern nint SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);

    private const uint ShgfiIcon = 0x00000100u;
    private const uint ShgfiUseFileAttributes = 0x00000010u;
    private const uint ShgfiLinkOverlay = 0x00008000u;
    private const int MaxExactCacheEntries = 512;

    private static readonly ConcurrentDictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, ImageSource> ExactCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> ExactCacheOrder = new();
    private static readonly HashSet<string> ExactExtensions = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".ico", ".lnk", ".url", ".cur", ".ani", ".scr" };
    private static readonly Lazy<Dispatcher> StaDispatcher = new(CreateStaDispatcher, LazyThreadSafetyMode.ExecutionAndPublication);

    private static Dispatcher CreateStaDispatcher()
    {
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); })
        {
            IsBackground = true,
            Name = "FolderTrail Icons"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    internal static void WarmFileIcon()
    {
        // The first non-folder lookup can load Shell file association data.
        // Use a synthetic name and SHGFI_USEFILEATTRIBUTES, with no real file access.
        try { For("", false); }
        catch (Exception error) { Paths.Log("File icon warm-up: " + error.Message); }
    }

    internal static bool TryGetFileIcon(string path, out ImageSource? icon)
        => Cache.TryGetValue(Path.GetExtension(path), out icon);

    internal static ImageSource? For(string path, bool folder, bool folderShortcut = false)
    {
        string key = folder ? "<folder>" : folderShortcut ? "<folder-link>" : Path.GetExtension(path);
        return Cache.GetOrAdd(key, static iconType =>
        {
            var info = new SHFILEINFO();
            bool isFolder = iconType is "<folder>" or "<folder-link>";
            uint flags = ShgfiIcon | ShgfiUseFileAttributes | (iconType == "<folder-link>" ? ShgfiLinkOverlay : 0u);
            uint attributes = isFolder ? 0x10u : 0x80u;
            // Retain the native large source so the grid and scaled displays do not enlarge a tiny list icon.
            SHGetFileInfo(isFolder ? "folder" : "sample" + iconType, attributes, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), flags);
            return ToFrozenBitmap(info.Icon);
        });
    }

    internal static bool NeedsExactIcon(string path, bool folder, uint attributes, bool isCloudPlaceholder)
    {
        if (isCloudPlaceholder) return false;
        if (folder)
        {
            // Windows honors custom desktop.ini folder icons only when the folder carries ReadOnly or System.
            const uint customFolderMask = (uint)(FileAttributes.ReadOnly | FileAttributes.System);
            return (attributes & customFolderMask) != 0 && File.Exists(Path.Combine(path, "desktop.ini"));
        }
        return ExactExtensions.Contains(Path.GetExtension(path));
    }

    internal static Task<T> RunOnStaAsync<T>(Func<T> action, CancellationToken token)
        => StaDispatcher.Value.InvokeAsync(action, DispatcherPriority.Background, token).Task;

    internal static async Task<ImageSource?> ForExactAsync(string path, DateTime modifiedUtc, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string key = path + "|" + modifiedUtc.Ticks;
        if (ExactCache.TryGetValue(key, out var cached)) return cached;
        return await RunOnStaAsync(() =>
        {
            if (token.IsCancellationRequested) return null;
            return ExtractExact(path, key);
        }, token).ConfigureAwait(false);
    }

     // Cache writes run on the shell icon STA. Concurrent reads need only the frozen image.
    private static ImageSource? ExtractExact(string path, string key)
    {
        if (ExactCache.TryGetValue(key, out var cached)) return cached;
        var info = new SHFILEINFO();
        SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<SHFILEINFO>(), ShgfiIcon);
        var image = ToFrozenBitmap(info.Icon);
        if (image == null) return null;
        if (ExactCacheOrder.Count >= MaxExactCacheEntries)
            ExactCache.TryRemove(ExactCacheOrder.Dequeue(), out _);
        ExactCache[key] = image;
        ExactCacheOrder.Enqueue(key);
        return image;
    }

    private static ImageSource? ToFrozenBitmap(nint iconHandle)
    {
        if (iconHandle == 0) return null;
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(iconHandle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DestroyIcon(iconHandle); }
    }
}
