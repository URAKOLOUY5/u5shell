using System;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Media;

namespace u5shell;

[ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IDesktopWallpaper
{
    void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
    [return: MarshalAs(UnmanagedType.LPWStr)]
    string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
    [return: MarshalAs(UnmanagedType.LPWStr)]
    string GetMonitorDevicePathAt(uint monitorIndex);
    uint GetMonitorDevicePathCount();
    RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorId);
    void SetBackgroundColor(uint color);
    uint GetBackgroundColor();
    void SetPosition(int position);
    int GetPosition();
    void SetSlideshow(IntPtr items);
    IntPtr GetSlideshow();
    void SetSlideshowOptions(int options, uint tick);
    void GetSlideshowOptions(out int options, out uint tick);
    void AdvanceSlideshow([MarshalAs(UnmanagedType.LPWStr)] string monitorId, int direction);
    int GetStatus();
    void Enable([MarshalAs(UnmanagedType.Bool)] bool enable);
}

[ComImport, Guid("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD")]
public class DesktopWallpaperClass
{
}

public class WallpaperInfo
{
    public string Path = "";
    public int Position = 4;
    public bool HasColor;
    public Color Color;
}

public static class WallpaperApi
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool SystemParametersInfo(uint action, uint param, StringBuilder value, uint flags);

    public static WallpaperInfo Get(ScreenInfo screen)
    {
        var info = new WallpaperInfo();
        IDesktopWallpaper api = null;
        try
        {
            api = (IDesktopWallpaper)new DesktopWallpaperClass();
            var count = api.GetMonitorDevicePathCount();
            for (uint i = 0; i < count; i++)
            {
                var id = api.GetMonitorDevicePathAt(i);
                RECT r;
                try
                {
                    r = api.GetMonitorRECT(id);
                }
                catch (Exception)
                {
                    continue;
                }

                if (r.left != screen.Left || r.top != screen.Top || r.right != screen.Right || r.bottom != screen.Bottom) continue;

                var path = api.GetWallpaper(id);
                if (path != null) info.Path = path;
                info.Position = api.GetPosition();
                var c = api.GetBackgroundColor();
                info.Color = Color.FromRgb((byte)(c & 0xFF), (byte)((c >> 8) & 0xFF), (byte)((c >> 16) & 0xFF));
                info.HasColor = true;
                break;
            }
        }
        catch (Exception)
        {
        }
        finally
        {
            if (api != null) Marshal.ReleaseComObject(api);
        }

        if (info.Path.Length == 0)
        {
            var sb = new StringBuilder(520);
            if (SystemParametersInfo(0x73, 520, sb, 0)) info.Path = sb.ToString();
        }
        return info;
    }
}