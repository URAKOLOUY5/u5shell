using System;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace u5shell;

public partial class StartWindow
{
    const double MinListWidth = 200;
    const double MinListHeight = 160;

    static readonly Cursor SizeWe = new Cursor(StandardCursorType.SizeWestEast);
    static readonly Cursor SizeNs = new Cursor(StandardCursorType.SizeNorthSouth);
    static readonly Cursor SizeNesw = new Cursor(StandardCursorType.TopRightCorner);
    static readonly Cursor SizeNwse = new Cursor(StandardCursorType.TopLeftCorner);

    // Only the edges facing away from the screen corner can move
    bool growRight = true;
    bool growUp = true;

    // Current drag edges
    bool sizingX, sizingY;
    Native.POINT sizeMouse;
    RECT sizeWindow;
    Size sizeList;
    Control side;
    Control searchBox;
    IPointer sizePointer;
    Border resizeGrab;

    bool Sizing
    {
        get { return sizingX || sizingY; }
    }

    void SetUpResize()
    {
        AddHandler(PointerMovedEvent, OnSizeMove, RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent, OnSizeStart, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, delegate(object sender, PointerReleasedEventArgs e)
        {
            if (e.InitialPressMouseButton != MouseButton.Left) return;
            if (!Sizing) return;
            e.Handled = true;
            ReleaseSizeCapture();
        }, RoutingStrategies.Tunnel);
        PointerCaptureLost += delegate { EndSize(); };
        PointerExited += delegate { if (!Sizing) Cursor = null; };
    }

    // Hit-test the resize handles
    void EdgeAt(PointerEventArgs e, out bool x, out bool y)
    {
        x = false;
        y = false;
        if (Still || context != null) return;
        double grab = 5;
        if (resizeGrab != null && !double.IsNaN(resizeGrab.Width) && resizeGrab.Width > 0) grab = resizeGrab.Width;
        var p = e.GetPosition(rootBox);
        var width = rootBox.Bounds.Width;
        var height = rootBox.Bounds.Height;
        if (p.X < 0 || p.Y < 0 || p.X > width || p.Y > height) return;
        x = growRight ? p.X >= width - grab : p.X <= grab;
        y = growUp ? p.Y <= grab : p.Y >= height - grab;
    }

    Cursor EdgeCursor(bool x, bool y)
    {
        if (x && y) return growRight == growUp ? SizeNesw : SizeNwse;
        if (x) return SizeWe;
        return y ? SizeNs : null;
    }

    void ReleaseSizeCapture()
    {
        if (sizePointer != null) sizePointer.Capture(null);
    }

    void OnSizeStart(object sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(rootBox).Properties.IsLeftButtonPressed) return;
        bool x, y;
        EdgeAt(e, out x, out y);
        if (!x && !y) return;
        e.Handled = true;
        HideChildren();
        sizeMouse = Native.CursorPosition();
        Native.GetWindowRect(hwnd, out sizeWindow);
        sizeList = new Size(list.Root.Bounds.Width, list.Root.Bounds.Height);
        e.Pointer.Capture(this);
        if (e.Pointer.Captured != this) return;
        sizePointer = e.Pointer;
        sizingX = x;
        sizingY = y;
        // Move and resize together to keep the opposite edge steady
        SizeToContent = SizeToContent.Manual;
    }

    void OnSizeMove(object sender, PointerEventArgs e)
    {
        if (!Sizing)
        {
            bool x, y;
            EdgeAt(e, out x, out y);
            Cursor = EdgeCursor(x, y);
            return;
        }
        e.Handled = true;
        var mouse = Native.CursorPosition();
        var w = sizeList.Width;
        var h = sizeList.Height;
        if (sizingX)
        {
            double room = growRight ? screen.Right - sizeWindow.right : sizeWindow.left - screen.Left;
            w += (mouse.X - sizeMouse.X) * (growRight ? 1 : -1) / scale;
            w = Math.Max(MinListWidth, Math.Min(w, sizeList.Width + Math.Max(0, room) / scale));
        }
        if (sizingY)
        {
            double room = growUp ? sizeWindow.top - screen.Top : screen.Bottom - sizeWindow.bottom;
            h += (mouse.Y - sizeMouse.Y) * (growUp ? -1 : 1) / scale;
            h = Math.Max(LowestList(), Math.Min(h, sizeList.Height + Math.Max(0, room) / scale));
        }
        SetListSize(w, h);

        var dw = (int)Math.Round((w - sizeList.Width) * scale);
        var dh = (int)Math.Round((h - sizeList.Height) * scale);
        Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, sizeWindow.left - (growRight ? 0 : dw), sizeWindow.top - (growUp ? dh : 0),
            sizeWindow.right - sizeWindow.left + dw, sizeWindow.bottom - sizeWindow.top + dh, Native.SWP_NOACTIVATE);
    }

    void EndSize()
    {
        if (!Sizing) return;
        sizingX = false;
        sizingY = false;
        sizePointer = null;
        Cursor = null;
        SizeToContent = SizeToContent.WidthAndHeight;
        // A click alone shouldn't save a new size
        if (list.Root.Width != sizeList.Width || list.Root.Height != sizeList.Height)
            StartSize.Save(new Size(list.Root.Width, list.Root.Height));
    }

    // Leave enough height for the sidebar buttons
    double LowestList()
    {
        return Math.Max(MinListHeight, side.DesiredSize.Height - searchBox.DesiredSize.Height);
    }

    void SetListSize(double w, double h)
    {
        // The theme limit only applies to automatic sizing
        list.Root.MaxHeight = double.PositiveInfinity;
        list.Root.Width = w;
        list.Root.Height = h;
        // .start-main.sized lets rows fill the list
        list.Mark("sized");
    }

    //  Clamp the saved size to the available space in DIPs
    void ApplySize(double roomWidth, double roomHeight)
    {
        var saved = StartSize.Get();
        if (saved == null) return;
        Thickness m = rootBox.Margin, p = rootBox.Padding, l = rootBox.BorderThickness;
        var w = Math.Min(saved.Value.Width, roomWidth - side.DesiredSize.Width - m.Left - m.Right - p.Left - p.Right - l.Left - l.Right);
        var h = Math.Min(saved.Value.Height, roomHeight - searchBox.DesiredSize.Height - m.Top - m.Bottom - p.Top - p.Bottom - l.Top - l.Bottom);
        SetListSize(Math.Max(MinListWidth, w), Math.Max(LowestList(), h));
    }
}

public static class StartSize
{
    static Size? size;
    static bool read;

    static string FileName
    {
        get { return ConfigFiles.State("start.size"); }
    }

    public static Size? Get()
    {
        if (read) return size;
        read = true;
        try
        {
            if (!File.Exists(FileName)) return size;
            var parts = File.ReadAllText(FileName).Trim().Split(' ');
            size = new Size(double.Parse(parts[0], CultureInfo.InvariantCulture), double.Parse(parts[1], CultureInfo.InvariantCulture));
        }
        catch (Exception e)
        {
            if (StartMenu.Log != null) StartMenu.Log("start menu size not read: " + e.Message);
        }
        return size;
    }

    public static void Save(Size value)
    {
        size = value;
        read = true;
        try
        {
            File.WriteAllText(FileName, string.Format(CultureInfo.InvariantCulture, "{0:0} {1:0}", value.Width, value.Height));
        }
        catch (Exception e)
        {
            if (StartMenu.Log != null) StartMenu.Log("start menu size not saved: " + e.Message);
        }
    }
}