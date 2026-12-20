using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Drawing = System.Drawing;

namespace u5shell;

public static class ClipboardHistory
{
    [DllImport("user32.dll")]
    static extern bool AddClipboardFormatListener(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool RemoveClipboardFormatListener(IntPtr h);

    [DllImport("user32.dll")]
    static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool OpenClipboard(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    static extern bool EmptyClipboard();

    [DllImport("user32.dll")]
    static extern IntPtr SetClipboardData(uint format, IntPtr data);

    [DllImport("user32.dll")]
    static extern IntPtr GetClipboardData(uint format);

    [DllImport("user32.dll")]
    static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint RegisterClipboardFormat(string name);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalLock(IntPtr h);

    [DllImport("kernel32.dll")]
    static extern bool GlobalUnlock(IntPtr h);

    [DllImport("kernel32.dll")]
    static extern IntPtr GlobalFree(IntPtr h);

    [DllImport("kernel32.dll")]
    static extern UIntPtr GlobalSize(IntPtr h);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern uint DragQueryFile(IntPtr hDrop, uint file, StringBuilder name, uint cch);

    [DllImport("gdi32.dll")]
    static extern bool DeleteObject(IntPtr h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int WideCharToMultiByte(uint codePage, uint flags, string wide, int wideLength, byte[] multi, int multiLength, IntPtr defaultChar, IntPtr usedDefault);

    const uint WM_CLIPBOARDUPDATE = 0x31D;
    const uint CF_TEXT = 1;
    const uint CF_BITMAP = 2;
    const uint CF_DIB = 8;
    const uint CF_UNICODETEXT = 13;
    const uint CF_HDROP = 15;
    const uint CF_DIBV5 = 17;
    const uint GMEM_MOVEABLE = 2;
    const int MaxTextLength = 4 * 1024 * 1024;
    const int MaxImageBytes = 40 * 1024 * 1024;
    const int ThumbHeight = 160;
    const int ThumbWidth = 480;

    static readonly uint PngFormat = RegisterClipboardFormat("PNG");
    static readonly uint ExcludeFormat = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    static readonly uint ViewerIgnoreFormat = RegisterClipboardFormat("Clipboard Viewer Ignore");
    static readonly uint IncludeFormat = RegisterClipboardFormat("CanIncludeInClipboardHistory");

    public static Action<string> Log;
    public static event Action Changed;

    // Newest first, including starred entries
    public static List<ClipEntry> Entries = new List<ClipEntry>();

    static readonly ClipboardStore store = new ClipboardStore();
    static Window source;
    static Win32Properties.CustomWindowStylesCallback sourceStyles;
    static Win32Properties.CustomWndProcHookCallback sourceHook;
    // Apps may publish several clipboard formats in stages
    static DispatcherTimer capture;
    static DispatcherTimer save;
    static bool loaded;
    static int tries;
    // Keep the saved order on the initial capture
    static bool starting;

    static int days = 30;
    static int items = 1000;
    static bool images = true;

    static void Write(string text)
    {
        if (Log != null) Log("clipboard: " + text);
    }

    public static bool Recording
    {
        get { return source != null; }
    }

    // Zero disables the corresponding history limit
    public static void Use(bool enabled, int keepDays, int keepItems, bool keepImages)
    {
        days = keepDays;
        items = keepItems;
        images = keepImages;
        Load();
        if (Trim()) Touch();
        if (enabled) Start();
        else Stop();
    }

    static void Load()
    {
        if (loaded) return;
        loaded = true;
        store.Log = Log;
        Entries = store.LoadIndex();
        save = new DispatcherTimer();
        save.Interval = TimeSpan.FromMilliseconds(500);
        save.Tick += delegate
        {
            save.Stop();
            store.SaveIndex(Entries);
        };
        capture = new DispatcherTimer();
        capture.Tick += delegate
        {
            capture.Stop();
            Capture();
        };
    }

    static void Start()
    {
        if (source != null) return;
        var listener = new Window();
        listener.Title = "u5shell.Clipboard";
        listener.WindowDecorations = WindowDecorations.None;
        listener.CanResize = false;
        listener.ShowInTaskbar = false;
        listener.ShowActivated = false;
        listener.Topmost = false;
        listener.Background = Brushes.Transparent;
        listener.TransparencyLevelHint = new WindowTransparencyLevel[] { WindowTransparencyLevel.Transparent };
        listener.WindowStartupLocation = WindowStartupLocation.Manual;
        listener.Position = new PixelPoint(-20000, -20000);
        listener.Width = 1;
        listener.Height = 1;
        Win32Properties.CustomWindowStylesCallback styles = delegate(uint style, uint ex) { return new ValueTuple<uint, uint>(style, ex | (uint)Native.WS_EX_TOOLWINDOW | (uint)Native.WS_EX_NOACTIVATE); };
        Win32Properties.AddWindowStylesCallback(listener, styles);
        source = listener;
        sourceStyles = styles;
        sourceHook = OnMessage;
        Win32Window.AddHook(listener, sourceHook);
        listener.Closed += delegate
        {
            if (sourceHook != null) { Win32Window.RemoveHook(listener, sourceHook); sourceHook = null; }
            if (sourceStyles != null) { Win32Properties.RemoveWindowStylesCallback(listener, sourceStyles); sourceStyles = null; }
            if (source == listener)
            {
                source = null;
                if (capture != null) capture.Stop();
            }
        };
        listener.Show();
        var handle = Win32Window.Handle(listener);
        if (handle == IntPtr.Zero || !AddClipboardFormatListener(handle)) Write("can not listen");
        Write(Entries.Count + " entries in " + store.Folder);
        starting = true;
        Schedule(500);
    }

    public static void Stop()
    {
        if (source != null)
        {
            var handle = Win32Window.Handle(source);
            if (handle != IntPtr.Zero) RemoveClipboardFormatListener(handle);
            if (sourceHook != null) Win32Window.RemoveHook(source, sourceHook);
            if (sourceStyles != null) Win32Properties.RemoveWindowStylesCallback(source, sourceStyles);
            var closing = source;
            source = null;
            sourceHook = null;
            sourceStyles = null;
            closing.Close();
            if (capture != null) capture.Stop();
        }
        if (save != null && save.IsEnabled)
        {
            save.Stop();
            store.SaveIndex(Entries);
        }
        store.Flush();
    }

    static IntPtr OnMessage(IntPtr h, uint msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            handled = true;
            starting = false;
            tries = 0;
            Schedule(120);
        }
        return IntPtr.Zero;
    }

    static void Schedule(int ms)
    {
        capture.Stop();
        capture.Interval = TimeSpan.FromMilliseconds(ms);
        capture.Start();
    }

    static void Capture()
    {
        var first = starting;
        if (!OpenClipboard(IntPtr.Zero))
        {
            if (++tries < 10) Schedule(100);
            else Write("could not be read, another program holds it");
            return;
        }
        try
        {
            if (Excluded()) return;
            var app = SourceApp();
            var now = DateTime.Now;

            if (IsClipboardFormatAvailable(CF_HDROP))
            {
                var files = ReadFiles();
                if (files != null && files.Length > 0) AddText(ClipKind.Files, string.Join("\n", files), app, now, first);
                return;
            }
            //  Office also renders copied text as an image. Prefer the text
            if (IsClipboardFormatAvailable(CF_UNICODETEXT))
            {
                var text = ReadText();
                if (!string.IsNullOrWhiteSpace(text))
                {
                    if (text.Length <= MaxTextLength) AddText(ClipKind.Text, text, app, now, first);
                    return;
                }
            }
            if (!images) return;
            //Prefer PNG to keep transparency
            var png = IsClipboardFormatAvailable(PngFormat) ? ReadBytes(PngFormat) : null;
            if (png != null) AddImage(png, null, app, now, first);
            else
            {
                var image = ReadImage();
                if (image != null) AddImage(null, image, app, now, first);
            }
        }
        catch (ExternalException)
        {
            // Clipboard is busy
            if (++tries < 10) Schedule(100);
            else Write("could not be read, another program holds it");
        }
        catch (Exception e)
        {
            Write("not recorded: " + e.Message);
        }
        finally
        {
            CloseClipboard();
        }
    }

    // Respect clipboard history opt-outs from password managers and other apps
    static bool Excluded()
    {
        if (IsClipboardFormatAvailable(ExcludeFormat) || IsClipboardFormatAvailable(ViewerIgnoreFormat)) return true;
        if (!IsClipboardFormatAvailable(IncludeFormat)) return false;
        var value = ReadBytes(IncludeFormat);
        // Zero means false
        return value != null && value.Length >= 4 && BitConverter.ToInt32(value, 0) == 0;
    }

    static string[] ReadFiles()
    {
        var handle = GetClipboardData(CF_HDROP);
        if (handle == IntPtr.Zero) return null;
        var count = DragQueryFile(handle, uint.MaxValue, null, 0);
        var files = new string[count];
        for (uint i = 0; i < count; i++)
        {
            var length = DragQueryFile(handle, i, null, 0);
            var name = new StringBuilder((int)length + 1);
            DragQueryFile(handle, i, name, (uint)name.Capacity);
            files[i] = name.ToString();
        }
        return files;
    }

    static string ReadText()
    {
        var handle = GetClipboardData(CF_UNICODETEXT);
        if (handle == IntPtr.Zero) return null;
        var address = GlobalLock(handle);
        if (address == IntPtr.Zero) return null;
        try
        {
            return Marshal.PtrToStringUni(address);
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    static byte[] ReadBytes(uint format)
    {
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        var size = GlobalSize(handle).ToUInt64();
        if (size == 0 || size > int.MaxValue) return null;
        var address = GlobalLock(handle);
        if (address == IntPtr.Zero) return null;
        try
        {
            var data = new byte[(int)size];
            Marshal.Copy(address, data, 0, data.Length);
            return data;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    static Drawing.Image ReadImage()
    {
        try
        {
            if (IsClipboardFormatAvailable(CF_DIB))
            {
                var dib = ReadBytes(CF_DIB);
                if (dib != null) return new Drawing.Bitmap(new MemoryStream(ToBmp(dib)));
            }
            if (IsClipboardFormatAvailable(CF_DIBV5))
            {
                var dib = ReadBytes(CF_DIBV5);
                if (dib != null) return new Drawing.Bitmap(new MemoryStream(ToBmp(dib)));
            }
            if (IsClipboardFormatAvailable(CF_BITMAP))
            {
                var bitmap = GetClipboardData(CF_BITMAP);
                if (bitmap != IntPtr.Zero) return Drawing.Bitmap.FromHbitmap(bitmap);
            }
        }
        catch (Exception)
        {
        }
        return null;
    }

    static byte[] ToBmp(byte[] dib)
    {
        if (dib.Length < 12) return null;
        var header = BitConverter.ToInt32(dib, 0);
        int offset;
        if (header == 12)
        {
            int bits = BitConverter.ToUInt16(dib, 10);
            offset = 14 + 12 + ((bits <= 8 ? 1 << bits : 0) * 3);
        }
        else
        {
            if (header < 40 || dib.Length < 40) return null;
            int bits = BitConverter.ToUInt16(dib, 14);
            var compression = BitConverter.ToInt32(dib, 16);
            var used = BitConverter.ToUInt32(dib, 32);
            var palette = 0;
            if (bits <= 8) palette = (int)(used != 0 ? used : (1u << bits)) * 4;
            else if (compression == 3 && header == 40) palette = 12;
            else if (compression == 6 && header == 40) palette = 16;
            offset = 14 + header + palette;
        }
        var bmp = new byte[14 + dib.Length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        var size = 14 + dib.Length;
        bmp[2] = (byte)size;
        bmp[3] = (byte)(size >> 8);
        bmp[4] = (byte)(size >> 16);
        bmp[5] = (byte)(size >> 24);
        bmp[10] = (byte)offset;
        bmp[11] = (byte)(offset >> 8);
        bmp[12] = (byte)(offset >> 16);
        bmp[13] = (byte)(offset >> 24);
        Buffer.BlockCopy(dib, 0, bmp, 14, dib.Length);
        return bmp;
    }

    static string SourceApp()
    {
        var owner = GetClipboardOwner();
        if (owner == IntPtr.Zero) owner = GetForegroundWindow();
        uint pid;
        Integrity.GetWindowThreadProcessId(owner, out pid);
        try
        {
            using (var p = Process.GetProcessById((int)pid)) return p.ProcessName;
        }
        catch (Exception)
        {
            return "";
        }
    }

    static string Hash(ClipKind kind, byte[] content)
    {
        return (int)kind + ":" + Convert.ToHexString(SHA256.HashData(content));
    }

    // Move duplicates to the top. Return true for an existing entry
    static bool Again(string hash, DateTime now, bool keep)
    {
        var old = Entries.Find(delegate(ClipEntry e) { return e.Hash == hash; });
        if (old == null) return false;
        if (keep) return true;
        old.Time = now;
        Entries.Remove(old);
        Entries.Insert(0, old);
        Touch();
        return true;
    }

    static void AddText(ClipKind kind, string text, string app, DateTime now, bool first)
    {
        var content = Encoding.UTF8.GetBytes(text);
        var hash = Hash(kind, content);
        if (Again(hash, now, first)) return;
        var entry = new ClipEntry();
        entry.Name = Guid.NewGuid().ToString("N");
        entry.Hash = hash;
        entry.Kind = kind;
        entry.Time = now;
        entry.App = app;
        entry.Long = text.Length > ClipboardStore.IndexText;
        entry.Text = entry.Long ? text.Substring(0, ClipboardStore.IndexText) : text;
        if (entry.Long) store.SaveItem(entry.Name, "text", content);
        Add(entry);
    }

    // Encode and encrypt large images off the UI thread
    static void AddImage(byte[] png, Drawing.Image image, string app, DateTime now, bool first)
    {
        Task.Run(delegate
        {
            try
            {
                var picture = image ?? Drawing.Image.FromStream(new MemoryStream(png));
                using (picture)
                {
                    if (png == null) png = Png(picture);
                    if (png.Length > MaxImageBytes) return;
                    var entry = new ClipEntry();
                    entry.Name = Guid.NewGuid().ToString("N");
                    entry.Hash = Hash(ClipKind.Image, png);
                    entry.Kind = ClipKind.Image;
                    entry.Time = now;
                    entry.App = app;
                    entry.Width = picture.Width;
                    entry.Height = picture.Height;
                    var scale = Math.Min(1, Math.Min((double)ThumbHeight / picture.Height, (double)ThumbWidth / picture.Width));
                    using (var thumb = new Drawing.Bitmap(picture, Math.Max(1, (int)(picture.Width * scale)), Math.Max(1, (int)(picture.Height * scale))))
                        store.SaveItem(entry.Name, "thumb", Png(thumb));
                    store.SaveItem(entry.Name, "image", png);
                    Dispatcher.UIThread.Post(delegate
                    {
                        if (Again(entry.Hash, now, first)) store.DeleteItem(entry.Name);
                        else Add(entry);
                    });
                }
            }
            catch (Exception e)
            {
                Write("image not recorded: " + e.Message);
            }
        });
    }

    static byte[] Png(Drawing.Image image)
    {
        var stream = new MemoryStream();
        image.Save(stream, Drawing.Imaging.ImageFormat.Png);
        return stream.ToArray();
    }

    static void Add(ClipEntry entry)
    {
        // Sort by capture time. Image encoding can finish out of order
        var at = Entries.FindIndex(delegate(ClipEntry e) { return e.Time <= entry.Time; });
        Entries.Insert(at < 0 ? Entries.Count : at, entry);
        Trim();
        Touch();
    }

    // Apply age and count limits to unstarred entries only
    static bool Trim()
    {
        var oldest = days > 0 ? DateTime.Today.AddDays(1 - days) : DateTime.MinValue;
        var count = 0;
        var gone = Entries.FindAll(delegate(ClipEntry e) { return !e.Starred && (e.Time < oldest || (items > 0 && ++count > items)); });
        foreach (var e in gone) Drop(e);
        return gone.Count > 0;
    }

    static void Drop(ClipEntry e)
    {
        Entries.Remove(e);
        store.DeleteItem(e.Name);
    }

    static void Touch()
    {
        save.Stop();
        save.Start();
        if (Changed != null) Changed();
    }

    public static void Delete(ClipEntry e)
    {
        Drop(e);
        Touch();
    }

    public static void Star(ClipEntry e)
    {
        e.Starred = !e.Starred;
        Touch();
    }

    // Keep starred entries
    public static void Clear()
    {
        foreach (var e in Entries.FindAll(delegate(ClipEntry x) { return !x.Starred; })) Drop(e);
        Touch();
    }

    // Return null for missing or damaged thumbnails
    public static byte[] Thumb(ClipEntry e)
    {
        return store.LoadItem(e.Name, "thumb");
    }

    //Return false if the clipboard write fails
    public static bool Copy(ClipEntry e)
    {
        try
        {
            if (e.Kind == ClipKind.Image)
            {
                var png = store.LoadItem(e.Name, "image");
                if (png == null) return false;
                var dib = DibFromPng(png);
                var hbitmap = HBitmapFromPng(png);
                if (!OpenClipboardWait())
                {
                    if (hbitmap != IntPtr.Zero) DeleteObject(hbitmap);
                    return false;
                }
                try
                {
                    EmptyClipboard();
                    var ok = SetData(PngFormat, png);
                    if (dib != null) SetData(CF_DIB, dib);
                    if (hbitmap != IntPtr.Zero && SetClipboardData(CF_BITMAP, hbitmap) != IntPtr.Zero) hbitmap = IntPtr.Zero;
                    return ok;
                }
                finally
                {
                    if (hbitmap != IntPtr.Zero) DeleteObject(hbitmap);
                    CloseClipboard();
                }
            }
            var text = e.Text;
            if (e.Long)
            {
                var whole = store.LoadItem(e.Name, "text");
                if (whole == null) return false;
                text = Encoding.UTF8.GetString(whole);
            }
            if (!OpenClipboardWait()) return false;
            try
            {
                EmptyClipboard();
                if (e.Kind == ClipKind.Files) return SetData(CF_HDROP, FileDrop(text.Split('\n')));
                var ok = SetData(CF_UNICODETEXT, Encoding.Unicode.GetBytes(text + "\0"));
                var ansi = AnsiBytes(text);
                if (ansi != null) SetData(CF_TEXT, ansi);
                return ok;
            }
            finally
            {
                CloseClipboard();
            }
        }
        catch (Exception x)
        {
            Write("copy failed: " + x.Message);
            return false;
        }
    }

    static bool OpenClipboardWait()
    {
        for (var i = 0; i < 5; i++)
        {
            if (OpenClipboard(IntPtr.Zero)) return true;
            System.Threading.Thread.Sleep(100);
        }
        return false;
    }

    static bool SetData(uint format, byte[] data)
    {
        var handle = GlobalAlloc(GMEM_MOVEABLE, new UIntPtr((uint)data.Length));
        if (handle == IntPtr.Zero) return false;
        var address = GlobalLock(handle);
        if (address == IntPtr.Zero)
        {
            GlobalFree(handle);
            return false;
        }
        Marshal.Copy(data, 0, address, data.Length);
        GlobalUnlock(handle);
        if (SetClipboardData(format, handle) == IntPtr.Zero)
        {
            GlobalFree(handle);
            return false;
        }
        return true;
    }

    static byte[] FileDrop(string[] files)
    {
        var stream = new MemoryStream();
        var w = new BinaryWriter(stream);
        w.Write(20);
        w.Write(0);
        w.Write(0);
        w.Write(0);
        w.Write(1);
        foreach (var file in files)
        {
            w.Write(Encoding.Unicode.GetBytes(file));
            w.Write((ushort)0);
        }
        w.Write((ushort)0);
        w.Flush();
        return stream.ToArray();
    }

    static byte[] AnsiBytes(string text)
    {
        var length = WideCharToMultiByte(0, 0, text, text.Length, null, 0, IntPtr.Zero, IntPtr.Zero);
        if (length <= 0) return null;
        var bytes = new byte[length + 1];
        WideCharToMultiByte(0, 0, text, text.Length, bytes, length, IntPtr.Zero, IntPtr.Zero);
        return bytes;
    }

    static IntPtr HBitmapFromPng(byte[] png)
    {
        try
        {
            using (var input = new MemoryStream(png))
            using (var bitmap = new Drawing.Bitmap(input))
                return bitmap.GetHbitmap();
        }
        catch (Exception)
        {
            return IntPtr.Zero;
        }
    }

    static byte[] DibFromPng(byte[] png)
    {
        try
        {
            using (var input = new MemoryStream(png))
            using (var bitmap = new Drawing.Bitmap(input))
            using (var output = new MemoryStream())
            {
                bitmap.Save(output, Drawing.Imaging.ImageFormat.Bmp);
                var bmp = output.ToArray();
                if (bmp.Length <= 14) return null;
                var dib = new byte[bmp.Length - 14];
                Buffer.BlockCopy(bmp, 14, dib, 0, dib.Length);
                return dib;
            }
        }
        catch (Exception)
        {
            return null;
        }
    }
}