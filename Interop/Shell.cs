using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TopBar.Interop;

internal sealed class DesktopItem
{
    public string Name { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string Group { get; set; } = string.Empty;
    public ImageSource? Icon { get; init; }
}

/// <summary>Reads the real desktop items, their icons, and opens them.</summary>
internal static class Shell
{
    // The four system items are not files, so they are addressed by their special-folder id.
    private static readonly (string Name, string Clsid, int Csidl)[] VirtualItems =
    {
        ("此电脑", "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}", 0x11),
        ("回收站", "::{645FF040-5081-101B-9F08-00AA002AF954}", 0x0A),
        ("网络", "::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", 0x12),
        ("控制面板", "::{21EC2020-3AEA-1069-A2DD-08002B30309D}", 0x03),
    };

    private static readonly Guid ImageListIid = new("46EB5926-582E-4017-9FDF-E8998DAA0950");

    /// <summary>
    /// The picture is drawn at 42 logical pixels, which is 53 real ones at 125% scaling. Keeping a little
    /// under twice that leaves room for a sharper display without holding 40 full 256 pixel bitmaps.
    /// </summary>
    private const int IconPixels = 96;

    public static IEnumerable<DesktopItem> SystemItems()
    {
        foreach (var (name, clsid, csidl) in VirtualItems)
            yield return new DesktopItem { Name = name, Path = clsid, Group = "工具", Icon = TryGetSpecialIcon(csidl) };
    }

    public static ImageSource? TryGetIcon(string path)
    {
        var info = new Win32.SHFILEINFO();
        if (Win32.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<Win32.SHFILEINFO>(),
                Win32.SHGFI_SYSICONINDEX) != IntPtr.Zero)
        {
            ImageSource? clean = FromImageList(info.iIcon);
            if (clean is not null) return clean;
        }

        // A few programs register no large artwork at all; the small icon the shell draws itself is
        // still better than nothing, even with the shortcut arrow on it.
        return FromFileIcon(path, Win32.SHGFI_ICON | Win32.SHGFI_LARGEICON);
    }

    /// <summary>Icon of a special folder such as This PC or the Recycle Bin.</summary>
    public static ImageSource? TryGetSpecialIcon(int csidl)
    {
        if (Win32.SHGetSpecialFolderLocation(IntPtr.Zero, csidl, out IntPtr pidl) != 0 || pidl == IntPtr.Zero)
            return null;

        try
        {
            var info = new Win32.SHFILEINFO();
            if (Win32.SHGetFileInfoPidl(pidl, 0, ref info, (uint)Marshal.SizeOf<Win32.SHFILEINFO>(),
                    Win32.SHGFI_SYSICONINDEX | Win32.SHGFI_PIDL) != IntPtr.Zero)
            {
                ImageSource? clean = FromImageList(info.iIcon);
                if (clean is not null) return clean;
            }

            return FromPidlIcon(pidl, Win32.SHGFI_ICON | Win32.SHGFI_PIDL);
        }
        finally
        {
            Win32.CoTaskMemFree(pidl);
        }
    }

    /// <summary>
    /// The artwork from the shell's own image list: the largest size first, then the next one down.
    /// An entry that comes back as a few stray pixels is not artwork, so it is passed over.
    /// </summary>
    private static ImageSource? FromImageList(int index)
    {
        foreach (int level in new[] { Win32.SHIL_JUMBO, Win32.SHIL_EXTRALARGE })
        {
            var iid = ImageListIid;
            if (Win32.SHGetImageList(level, ref iid, out var list) != 0 || list is null) continue;
            if (list.GetIcon(index, Win32.ILD_TRANSPARENT, out IntPtr hIcon) != 0 || hIcon == IntPtr.Zero) continue;

            try
            {
                BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                if (!HasArtwork(source)) continue;
                return Shrink(source, IconPixels);
            }
            finally
            {
                Win32.DestroyIcon(hIcon);
            }
        }
        return null;
    }

    private static ImageSource? FromFileIcon(string path, uint flags)
    {
        var info = new Win32.SHFILEINFO();
        if (Win32.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf<Win32.SHFILEINFO>(), flags) == IntPtr.Zero ||
            info.hIcon == IntPtr.Zero)
            return null;

        try
        {
            return FromHandle(info.hIcon);
        }
        finally
        {
            Win32.DestroyIcon(info.hIcon);
        }
    }

    private static ImageSource? FromPidlIcon(IntPtr pidl, uint flags)
    {
        var info = new Win32.SHFILEINFO();
        if (Win32.SHGetFileInfoPidl(pidl, 0, ref info, (uint)Marshal.SizeOf<Win32.SHFILEINFO>(), flags) == IntPtr.Zero ||
            info.hIcon == IntPtr.Zero)
            return null;

        try
        {
            return FromHandle(info.hIcon);
        }
        finally
        {
            Win32.DestroyIcon(info.hIcon);
        }
    }

    private static ImageSource? FromHandle(IntPtr hIcon)
    {
        BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(hIcon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        return HasArtwork(source) ? Shrink(source, IconPixels) : null;
    }

    /// <summary>
    /// A lookup that succeeds can still hand back a picture with almost nothing in it: three of the
    /// programs on this desktop do. What counts as artwork is a mark that fills a fair part of the
    /// square in both directions, not a speck in one corner.
    /// </summary>
    private static bool HasArtwork(BitmapSource source)
    {
        int w = source.PixelWidth, h = source.PixelHeight;
        if (w <= 0 || h <= 0) return false;

        var flat = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
        var pixels = new byte[w * h * 4];
        flat.CopyPixels(pixels, w * 4, 0);

        int minX = w, minY = h, maxX = -1, maxY = -1, painted = 0;
        for (int y = 0; y < h; y++)
        {
            int row = y * w * 4;
            for (int x = 0; x < w; x++)
            {
                if (pixels[row + x * 4 + 3] <= 24) continue;
                painted++;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        }

        if (painted == 0) return false;
        double cover = painted / (double)(w * h);
        double boxW = (maxX - minX + 1) / (double)w;
        double boxH = (maxY - minY + 1) / (double)h;
        return cover >= 0.04 && boxW >= 0.4 && boxH >= 0.4;
    }

    /// <summary>
    /// Redraws the picture at the size it is shown at, a little above it so a higher scaling still has
    /// detail to work with. The full-size bitmap is then free to go.
    /// </summary>
    private static ImageSource Shrink(BitmapSource source, int size)
    {
        var visual = new DrawingVisual();
        using (DrawingContext context = visual.RenderOpen())
            context.DrawImage(source, new Rect(0, 0, size, size));

        var target = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.Freeze();
        return target;
    }

    public static void Launch(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }
}
