using System;
using System.IO;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace u5shell;

public class DesktopWindow : Window
{
    ScreenInfo screen;
    string signature;
    bool hasFallback;
    Color fallbackColor;
    Win32Properties.CustomWndProcHookCallback hook;
    Win32Properties.CustomWindowStylesCallback styles;

    public DesktopWindow(ScreenInfo screen, int index, DesktopSettings settings)
    {
        WindowTheme.Attach(this, "desktop");
        this.screen = screen;
        WindowDecorations = WindowDecorations.None;
        CanResize = false;
        // ShowInTaskbar=false shares an owner with popups and lowers them too. Use the native style instead.
        ShowActivated = false;
        Topmost = false;
        Background = Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Position = new PixelPoint(screen.Left, screen.Top);
        Width = screen.Width / screen.Scaling;
        Height = screen.Height / screen.Scaling;
        const uint WS_EX_APPWINDOW = 0x40000;
        styles = (style, ex) => (style, (ex & ~WS_EX_APPWINDOW) | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW);
        Win32Properties.AddWindowStylesCallback(this, styles);
        hook = delegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Native.WM_WINDOWPOSCHANGING)
            {
                var pos = (Native.WINDOWPOS)Marshal.PtrToStructure(lParam, typeof(Native.WINDOWPOS));
                pos.hwndInsertAfter = Native.HWND_BOTTOM;
                pos.flags = pos.flags & ~Native.SWP_NOZORDER;
                Marshal.StructureToPtr(pos, lParam, false);
            }
            return IntPtr.Zero;
        };
        Win32Window.AddHook(this, hook);
        Opened += delegate
        {
            var h = Win32Window.Handle(this);
            Native.SetWindowPos(h, Native.HWND_BOTTOM, screen.Left, screen.Top, screen.Width, screen.Height, Native.SWP_NOACTIVATE);
            var root = Content as Border;
            if (root != null && root.Background == null && hasFallback) root.Background = new SolidColorBrush(fallbackColor);
        };
        Closed += delegate
        {
            Win32Window.RemoveHook(this, hook);
            Win32Properties.RemoveWindowStylesCallback(this, styles);
        };
        Apply(index, settings);
    }

    public void Apply(int index, DesktopSettings settings)
    {
        var next = settings.Wallpaper + "\n" + settings.Fit;
        if (next == signature) return;
        signature = next;
        var info = WallpaperApi.Get(screen);
        hasFallback = info.HasColor && !(settings.Wallpaper.StartsWith("#") || settings.Wallpaper.ToLowerInvariant().StartsWith("rgb"));
        fallbackColor = info.Color;
        Content = BuildRoot(screen, index, settings);
    }

    public static Border BuildRoot(ScreenInfo screen, int index, DesktopSettings settings)
    {
        var root = new ShellBox();
        root.Classes.Add("desktop");
        root.Classes.Add("screen-" + (index + 1));
        if (screen.Primary) root.Classes.Add("primary");

        var info = WallpaperApi.Get(screen);
        var picture = new Border();
        var wallpaper = settings.Wallpaper;
        var lower = wallpaper.ToLowerInvariant();
        if (lower.StartsWith("#") || lower.StartsWith("rgb"))
        {
            root.Background = new SolidColorBrush(CssColors.Parse(wallpaper));
        }
        else
        {
            var path = lower == "system" ? info.Path : wallpaper;
            var fit = settings.Fit;
            if (fit == "system") fit = FitFromPosition(info.Position);
            var image = LoadImage(path, screen.Width, fit);
            if (image != null) picture.Background = MakeBrush(image, fit);
        }
        root.Child = picture;
        return root;
    }

    static string FitFromPosition(int position)
    {
        if (position == 0) return "center";
        if (position == 1) return "tile";
        if (position == 2) return "stretch";
        if (position == 3) return "fit";
        return "fill";
    }

    static Bitmap LoadImage(string path, int width, string fit)
    {
        if (path == null || path.Length == 0 || !File.Exists(path)) return null;
        try
        {
            using (var stream = File.OpenRead(path))
            {
                if (fit == "fill" || fit == "fit" || fit == "stretch") return Bitmap.DecodeToWidth(stream, width, BitmapInterpolationMode.HighQuality);
                return new Bitmap(stream);
            }
        }
        catch (Exception)
        {
            return null;
        }
    }

    static IBrush MakeBrush(Bitmap image, string fit)
    {
        var brush = new ImageBrush(image);
        if (fit == "fit") brush.Stretch = Stretch.Uniform;
        else if (fit == "stretch") brush.Stretch = Stretch.Fill;
        else if (fit == "center") brush.Stretch = Stretch.None;
        else if (fit == "tile")
        {
            brush.Stretch = Stretch.Fill;
            brush.TileMode = TileMode.Tile;
            brush.DestinationRect = new RelativeRect(0, 0, image.Size.Width, image.Size.Height, RelativeUnit.Absolute);
        }
        else brush.Stretch = Stretch.UniformToFill;
        return brush;
    }
}