using System;
using System.Runtime.InteropServices;
using Avalonia;

namespace u5shell;

public static class Thumbnail
{
    [StructLayout(LayoutKind.Sequential)]
    struct DWM_THUMBNAIL_PROPERTIES
    {
        public uint dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        public bool fVisible;
        public bool fSourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr thumb);

    [DllImport("dwmapi.dll")]
    static extern int DwmUnregisterThumbnail(IntPtr thumb);

    [DllImport("dwmapi.dll")]
    static extern int DwmQueryThumbnailSourceSize(IntPtr thumb, out SIZE size);

    [DllImport("dwmapi.dll")]
    static extern int DwmUpdateThumbnailProperties(IntPtr thumb, ref DWM_THUMBNAIL_PROPERTIES props);

    // Zero if DWM has no preview
    public static IntPtr Create(IntPtr dest, IntPtr source)
    {
        IntPtr thumb;
        if (DwmRegisterThumbnail(dest, source, out thumb) != 0) return IntPtr.Zero;
        // Use client bounds for both the preview and the size query
        var p = new DWM_THUMBNAIL_PROPERTIES();
        p.dwFlags = 0x10 | 0x8;
        p.fVisible = false;
        p.fSourceClientAreaOnly = true;
        DwmUpdateThumbnailProperties(thumb, ref p);
        SIZE size;
        if (DwmQueryThumbnailSourceSize(thumb, out size) == 0 && size.cx > 0 && size.cy > 0) return thumb;
        DwmUnregisterThumbnail(thumb);
        return IntPtr.Zero;
    }

    public static bool SourceSize(IntPtr thumb, out int width, out int height)
    {
        width = 0;
        height = 0;
        SIZE source;
        if (DwmQueryThumbnailSourceSize(thumb, out source) != 0 || source.cx <= 0 || source.cy <= 0) return false;
        width = source.cx;
        height = source.cy;
        return true;
    }

    // Fit in destination pixels without upscaling
    public static bool Fit(IntPtr thumb, double boxWidth, double boxHeight, out int width, out int height)
    {
        width = 0;
        height = 0;
        int sourceWidth;
        int sourceHeight;
        if (!SourceSize(thumb, out sourceWidth, out sourceHeight)) return false;
        var f = Math.Min(1, Math.Min(boxWidth / sourceWidth, boxHeight / sourceHeight));
        width = Math.Max(1, (int)(sourceWidth * f));
        height = Math.Max(1, (int)(sourceHeight * f));
        return true;
    }

    // Center in the destination rectangle. Never enlarge the source
    public static void Place(IntPtr thumb, Rect box, byte opacity = 255)
    {
        int width;
        int height;
        if (box.Width <= 0 || box.Height <= 0 || !Fit(thumb, box.Width, box.Height, out width, out height)) return;
        PlaceSized(thumb, new Rect(box.Left + (box.Width - width) / 2, box.Top + (box.Height - height) / 2, width, height), opacity);
    }

    //  Reuse the size from layout during the switcher animation
    public static void PlaceSized(IntPtr thumb, Rect box, byte opacity)
    {
        if (box.Width <= 0 || box.Height <= 0) return;
        var p = new DWM_THUMBNAIL_PROPERTIES();
        p.dwFlags = 0x1 | 0x4 | 0x8;
        p.rcDestination.left = (int)Math.Round(box.Left);
        p.rcDestination.top = (int)Math.Round(box.Top);
        p.rcDestination.right = p.rcDestination.left + (int)Math.Round(box.Width);
        p.rcDestination.bottom = p.rcDestination.top + (int)Math.Round(box.Height);
        p.opacity = opacity;
        p.fVisible = true;
        DwmUpdateThumbnailProperties(thumb, ref p);
    }

    public static void SetOpacity(IntPtr thumb, byte opacity)
    {
        var p = new DWM_THUMBNAIL_PROPERTIES { dwFlags = 0x4, opacity = opacity };
        DwmUpdateThumbnailProperties(thumb, ref p);
    }

    public static void Release(IntPtr thumb)
    {
        if (thumb != IntPtr.Zero) DwmUnregisterThumbnail(thumb);
    }
}