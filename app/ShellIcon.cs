using System;
using System.Runtime.InteropServices;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using Avalonia;
using Avalonia.Media;
using Avalonia.Platform;
using AvaloniaBitmap = Avalonia.Media.Imaging.Bitmap;
using DrawingBitmap = System.Drawing.Bitmap;

namespace u5shell;

[StructLayout(LayoutKind.Sequential)]
public struct SIZE
{
    public int cx;
    public int cy;
}

[ComImport, Guid("BCC18B79-BA16-442F-80C4-8A59C30C463B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellItemImageFactory
{
    [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr hbitmap);
}

public static class ShellIcon
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr bindContext, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    struct NativeBitmap
    {
        public int Type, Width, Height, WidthBytes;
        public ushort Planes, BitsPixel;
        public IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitCount;
        public uint Compression, SizeImage;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ClrUsed, ClrImportant;
    }

    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    static extern int GetObject(IntPtr handle, int size, out NativeBitmap bitmap);

    [DllImport("gdi32.dll")]
    static extern int GetDIBits(IntPtr dc, IntPtr bitmap, uint start, uint lines, IntPtr bits, ref BitmapInfoHeader info, uint usage);

    [DllImport("user32.dll")]
    static extern IntPtr GetDC(IntPtr window);

    [DllImport("user32.dll")]
    static extern int ReleaseDC(IntPtr window, IntPtr dc);

    public static IImage Get(string aumid, int size)
    {
        return FromPath("shell:AppsFolder\\" + aumid, size);
    }

    public static IImage FromPath(string path, int size)
    {
        IShellItemImageFactory factory = null;
        var hbitmap = IntPtr.Zero;
        try
        {
            var iid = typeof(IShellItemImageFactory).GUID;
            var hr = SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out factory);
            if (hr != 0 || factory == null) return null;

            var s = new SIZE();
            s.cx = size;
            s.cy = size;
            if (factory.GetImage(s, 0, out hbitmap) != 0 || hbitmap == IntPtr.Zero) return null;

            return FromHBitmap(hbitmap);
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (hbitmap != IntPtr.Zero) DeleteObject(hbitmap);
            if (factory != null) Marshal.ReleaseComObject(factory);
        }
    }

    public static IImage FromHBitmap(IntPtr hbitmap)
    {
        if (hbitmap == IntPtr.Zero) return null;
        var alpha = ReadAlphaBitmap(hbitmap);
        if (alpha != null) return alpha;
        using (var bmp = DrawingBitmap.FromHbitmap(hbitmap))
            return FromBitmap(bmp);
    }

    static unsafe IImage ReadAlphaBitmap(IntPtr hbitmap)
    {
        NativeBitmap bitmap;
        if (GetObject(hbitmap, Marshal.SizeOf<NativeBitmap>(), out bitmap) == 0 || bitmap.BitsPixel != 32 ||
            bitmap.Width <= 0 || bitmap.Height <= 0) return null;
        var stride = checked(bitmap.Width * 4);
        var pixels = new byte[checked(stride * bitmap.Height)];
        var info = new BitmapInfoHeader
        {
            Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
            Width = bitmap.Width,
            Height = -bitmap.Height,
            Planes = 1,
            BitCount = 32
        };
        var dc = GetDC(IntPtr.Zero);
        if (dc == IntPtr.Zero) return null;
        fixed (byte* data = pixels)
        {
            try
            {
                if (GetDIBits(dc, hbitmap, 0, (uint)bitmap.Height, (IntPtr)data, ref info, 0) != bitmap.Height) return null;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, dc);
            }
            var hasAlpha = false;
            var straight = false;
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var a = pixels[i + 3];
                if (a != 0) hasAlpha = true;
                if (pixels[i] > a || pixels[i + 1] > a || pixels[i + 2] > a) straight = true;
            }
            if (!hasAlpha) return null;
            return new AvaloniaBitmap(Avalonia.Platform.PixelFormat.Bgra8888,
                straight ? AlphaFormat.Unpremul : AlphaFormat.Premul, (IntPtr)data,
                new PixelSize(bitmap.Width, bitmap.Height), new Vector(96, 96), stride);
        }
    }
    public static IImage FromHIcon(IntPtr hicon)
    {
        if (hicon == IntPtr.Zero) return null;
        using (var icon = Icon.FromHandle(hicon))
        using (var bitmap = icon.ToBitmap())
            return FromBitmap(bitmap);
    }

    public static IImage FromBitmap(DrawingBitmap bmp)
    {
        using (var stream = new MemoryStream())
        {
            bmp.Save(stream, ImageFormat.Png);
            stream.Position = 0;
            return new AvaloniaBitmap(stream);
        }
    }
}