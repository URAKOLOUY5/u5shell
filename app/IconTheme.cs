using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace u5shell;

public static class IconTheme
{
    public static Action<string> Log;
    //  Redraw when the theme or its files change
    public static event Action Changed;

    static IconLookup lookup;
    static string chosen;
    static readonly Dictionary<(string, int, Color), IImage> drawn = new();
    static readonly Dictionary<string, FileSystemWatcher> watchers = new(StringComparer.OrdinalIgnoreCase);
    static IDisposable settle;

    public static void Use(string setting)
    {
        if (setting == chosen) return;
        chosen = setting;
        Reset();
    }

    static void Reset()
    {
        var roots = IconLookup.Roots().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        lookup = new IconLookup(chosen, roots);
        drawn.Clear();
        foreach (var root in roots)
            if (!watchers.ContainsKey(root)) Watch(root);
        Changed?.Invoke();
    }

    static void Watch(string root)
    {
        void ChangedFile(object sender, FileSystemEventArgs args)
        {
            Dispatcher.UIThread.Post(() =>
            {
                settle?.Dispose();
                settle = DispatcherTimer.RunOnce(Reset, TimeSpan.FromMilliseconds(300));
            }, DispatcherPriority.Background);
        }

        try
        {
            if (root == IconLookup.UserIcons) Directory.CreateDirectory(root);
            else if (!Directory.Exists(root)) return;
            var watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true };
            watcher.Changed += ChangedFile;
            watcher.Created += ChangedFile;
            watcher.Deleted += ChangedFile;
            watcher.Renamed += ChangedFile;
            watcher.EnableRaisingEvents = true;
            watchers.Add(root, watcher);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Log?.Invoke("watch icons " + root + ": " + e.Message);
        }
    }

    public static string Find(string name, int size = 16, double scale = 1) => lookup?.Find(name, size, scale);

    //  Render at the requested pixel size and use the text color for currentColor
    public static IImage Draw(string file, int pixels, Color color)
    {
        if (pixels <= 0) return null;
        var key = (file, pixels, color);
        IImage result;
        if (drawn.TryGetValue(key, out result)) return result;
        try
        {
            result = file.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) ? Svg(file, pixels, color) : Raster(file, pixels);
        }
        catch (Exception e)
        {
            if (Log != null) Log("icon " + Path.GetFileName(file) + ": " + e.Message);
        }
        drawn[key] = result;
        return result;
    }

    static IImage Raster(string file, int pixels)
    {
        using var source = file.EndsWith(".xpm", StringComparison.OrdinalIgnoreCase)
            ? Xpm.Load(file) : new Bitmap(new MemoryStream(File.ReadAllBytes(file)));
        var bitmap = new RenderTargetBitmap(new PixelSize(pixels, pixels));
        using (var dc = bitmap.CreateDrawingContext())
        {
            dc.DrawImage(source, new Rect(0, 0, pixels, pixels));
        }
        return bitmap;
    }

    static IImage Svg(string file, int pixels, Color color)
    {
        var svg = new SvgImage(XDocument.Load(file).Root);
        var box = svg.ViewBox;
        var zoom = pixels / Math.Max(box.Width, box.Height);
        var bitmap = new RenderTargetBitmap(new PixelSize(pixels, pixels));
        using (var dc = bitmap.CreateDrawingContext())
        {
            using (dc.PushTransform(Matrix.CreateTranslation((pixels - box.Width * zoom) / 2, (pixels - box.Height * zoom) / 2)))
            using (dc.PushTransform(Matrix.CreateScale(zoom, zoom)))
            using (dc.PushTransform(Matrix.CreateTranslation(-box.X, -box.Y)))
            {
                svg.Draw(dc, color);
            }
        }
        return bitmap;
    }

}