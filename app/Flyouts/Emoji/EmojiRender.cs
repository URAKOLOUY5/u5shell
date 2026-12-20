using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;

namespace u5shell;

public static unsafe class EmojiRender
{
    [DllImport("d2d1.dll")]
    static extern int D2D1CreateFactory(int type, ref Guid iid, void* options, out IntPtr factory);

    [DllImport("dwrite.dll")]
    static extern int DWriteCreateFactory(int type, ref Guid iid, out IntPtr factory);

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateCompatibleDC(IntPtr dc);

    [DllImport("gdi32.dll")]
    static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER info, uint usage, out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll")]
    static extern IntPtr SelectObject(IntPtr dc, IntPtr o);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr o);

    [DllImport("gdi32.dll")]
    static extern bool DeleteDC(IntPtr dc);

    [StructLayout(LayoutKind.Sequential)]
    struct BITMAPINFOHEADER
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ClrUsed, ClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RenderTargetProperties
    {
        public int Type, Format, AlphaMode;
        public float DpiX, DpiY;
        public int Usage, MinLevel;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RectF
    {
        public float Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ColorF
    {
        public float R, G, B, A;
    }

    class Job
    {
        public string Emoji;
        public int Size;
        public Action<IImage> Done;
    }

    //Each worker owns its drawing resources
    [ThreadStatic] static IntPtr factory, write, target, brush, dc, bitmap, bits;
    [ThreadStatic] static int canvas;
    [ThreadStatic] static Dictionary<int, IntPtr> formats;

    static ConcurrentDictionary<string, IImage> made = new ConcurrentDictionary<string, IImage>();
    // NewPage clears only the page queue
    static Queue<Job> page = new Queue<Job>();
    static Queue<Job> others = new Queue<Job>();
    static readonly object jobs = new object();
    static bool started;

    static void* Method(IntPtr o, int place)
    {
        return (*(void***)o)[place];
    }

    static void Check(int result)
    {
        Marshal.ThrowExceptionForHR(result);
    }

    static void Setup()
    {
        if (target != IntPtr.Zero) return;
        var iid = new Guid("06152247-6f50-465a-9245-118bfd3b6007");
        Check(D2D1CreateFactory(0, ref iid, null, out factory));
        iid = new Guid("b859ee5a-d838-4b5b-a2e8-1adc7d93db48");
        Check(DWriteCreateFactory(0, ref iid, out write));

        // Use a software DC target with premultiplied BGRA at 96 DPI
        var properties = new RenderTargetProperties { Type = 1, Format = 87, AlphaMode = 1, DpiX = 96, DpiY = 96 };
        IntPtr made;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, RenderTargetProperties*, IntPtr*, int>)Method(factory, 16))(factory, &properties, &made));
        // ClearType needs an opaque background. Use grayscale here
        ((delegate* unmanaged[Stdcall]<IntPtr, int, void>)Method(made, 34))(made, 2);
        var white = new ColorF { R = 1, G = 1, B = 1, A = 1 };
        IntPtr color;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, ColorF*, void*, IntPtr*, int>)Method(made, 8))(made, &white, null, &color));
        brush = color;
        target = made;
    }

    // Center a single line at this font size
    static IntPtr Format(int size)
    {
        IntPtr format;
        if (formats == null) formats = new Dictionary<int, IntPtr>();
        if (formats.TryGetValue(size, out format)) return format;
        fixed (char* family = "Segoe UI Emoji")
        fixed (char* locale = "en-us")
        {
            IntPtr created;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, char*, IntPtr, int, int, int, float, char*, IntPtr*, int>)Method(write, 15))
                (write, family, IntPtr.Zero, 400, 0, 5, size, locale, &created));
            format = created;
        }
        ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Method(format, 3))(format, 2);
        ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Method(format, 4))(format, 2);
        ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Method(format, 5))(format, 1);
        formats[size] = format;
        return format;
    }

    // Cache hits call back immediately. A null result means the font couldn't draw a single glyph.
    public static void Get(string emoji, int size, bool ofPage, Action<IImage> done)
    {
        IImage picture;
        if (made.TryGetValue(size + emoji, out picture))
        {
            if (done != null) done(picture);
            return;
        }
        lock (jobs)
        {
            if (!started) Start();
            (ofPage ? page : others).Enqueue(new Job { Emoji = emoji, Size = size, Done = done });
            Monitor.Pulse(jobs);
        }
    }

    // Drop requests for the previous page
    public static void NewPage()
    {
        lock (jobs) page.Clear();
    }

    static void Start()
    {
        started = true;
        for (var i = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2)); i > 0; i--)
        {
            var thread = new Thread(Work);
            thread.IsBackground = true;
            thread.Name = "emoji";
            thread.Start();
        }
    }

    static void Work()
    {
        while (true)
        {
            Job job;
            lock (jobs)
            {
                while (page.Count == 0 && others.Count == 0) Monitor.Wait(jobs);
                job = page.Count > 0 ? page.Dequeue() : others.Dequeue();
            }
            var picture = made.GetOrAdd(job.Size + job.Emoji, delegate
            {
                try
                {
                    Setup();
                    return Draw(job.Emoji, job.Size);
                }
                catch (Exception)
                {
                    return null;
                }
            });
            // Run callbacks after input but before idle work
            if (job.Done != null) Dispatcher.UIThread.Post(delegate { job.Done(picture); }, DispatcherPriority.Background);
        }
    }

    // Reuse the thread's bitmap until the size changes
    static void Canvas(int width, int height)
    {
        if (canvas == width) return;
        if (dc == IntPtr.Zero) dc = CreateCompatibleDC(IntPtr.Zero);
        var info = new BITMAPINFOHEADER { Size = sizeof(BITMAPINFOHEADER), Width = width, Height = -height, Planes = 1, BitCount = 32 };
        var next = CreateDIBSection(dc, ref info, 0, out var memory, IntPtr.Zero, 0);
        SelectObject(dc, next);
        if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
        bitmap = next;
        bits = memory;
        canvas = width;
        var area = new RECT { left = 0, top = 0, right = width, bottom = height };
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, RECT*, int>)Method(target, 57))(target, dc, &area));
    }

    static IImage Draw(string emoji, int size)
    {
        var side = (int)Math.Ceiling(size * 1.4);
        // Leave room on both sides to detect split glyphs
        var width = side * 2;
        Canvas(width, side);
        ((delegate* unmanaged[Stdcall]<IntPtr, void>)Method(target, 48))(target);
        var none = new ColorF();
        ((delegate* unmanaged[Stdcall]<IntPtr, ColorF*, void>)Method(target, 47))(target, &none);
        var layout = new RectF { Right = width, Bottom = side };
        // D2D1_DRAW_TEXT_OPTIONS_ENABLE_COLOR_FONT
        fixed (char* text = emoji)
            ((delegate* unmanaged[Stdcall]<IntPtr, char*, int, IntPtr, RectF*, IntPtr, int, int, void>)Method(target, 27))
                (target, text, emoji.Length, Format(size), &layout, brush, 4, 0);
        Check(((delegate* unmanaged[Stdcall]<IntPtr, long*, long*, int>)Method(target, 49))(target, null, null));

        // Ink outside the center square usually means multiple glyphs
        var left = (width - side) / 2;
        var pixels = (int*)bits;
        for (var y = 0; y < side; y++)
        for (var x = 0; x < width; x++)
            if ((x < left - 2 || x >= left + side + 2) && (pixels[y * width + x] >> 24) != 0) return null;

        //Crop to the center square
        var picture = new WriteableBitmap(new PixelSize(side, side), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var buffer = picture.Lock())
        {
            var source = (byte*)bits + left * 4;
            var destination = (byte*)buffer.Address;
            for (var y = 0; y < side; y++)
                Buffer.MemoryCopy(source + y * width * 4, destination + y * buffer.RowBytes, buffer.RowBytes, side * 4);
        }
        return picture;
    }
}