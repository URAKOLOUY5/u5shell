using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;

namespace u5shell;

[StructLayout(LayoutKind.Sequential)]
public struct RECT
{
    public int left;
    public int top;
    public int right;
    public int bottom;
}

public static class Native
{
    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public const int WS_EX_TOOLWINDOW = 0x80;
    public const uint SWP_NOSIZE = 0x1;
    public const uint SWP_NOMOVE = 0x2;
    public const uint SWP_NOZORDER = 0x4;
    public const uint SWP_NOACTIVATE = 0x10;
    public const int WM_WINDOWPOSCHANGING = 0x46;
    const int WM_MOUSEACTIVATE = 0x21;
    const int MA_NOACTIVATE = 3;
    public static readonly IntPtr HWND_BOTTOM = new IntPtr(1);
    public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);

    const uint ABM_NEW = 0;
    const uint ABM_REMOVE = 1;
    const uint ABM_QUERYPOS = 2;
    const uint ABM_SETPOS = 3;
    public const uint ABE_LEFT = 0;
    public const uint ABE_TOP = 1;
    public const uint ABE_RIGHT = 2;
    public const uint ABE_BOTTOM = 3;
    public const int ABN_POSCHANGED = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct APPBARDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public uint uCallbackMessage;
        public uint uEdge;
        public RECT rc;
        public IntPtr lParam;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPOS
    {
        public IntPtr hwnd;
        public IntPtr hwndInsertAfter;
        public int x;
        public int y;
        public int cx;
        public int cy;
        public uint flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MARGINS
    {
        public int left;
        public int right;
        public int top;
        public int bottom;
    }

    [DllImport("shell32.dll")]
    static extern IntPtr SHAppBarMessage(uint message, ref APPBARDATA data);

    [DllImport("user32.dll")]
    public static extern int GetWindowLong(IntPtr h, int index);

    [DllImport("user32.dll")]
    public static extern int SetWindowLong(IntPtr h, int index, int value);

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string name);

    [DllImport("dwmapi.dll")]
    static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS margins);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr h, out RECT r);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr h);

    [DllImport("user32.dll")]
    public static extern bool IsWindow(IntPtr h);

    public static void MakeToolWindow(IntPtr h)
    {
        SetWindowLong(h, GWL_EXSTYLE, GetWindowLong(h, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
    }

    public static Win32Properties.CustomWndProcHookCallback RefuseFocus(TopLevel top)
    {
        Win32Properties.CustomWndProcHookCallback hook = OnMouseActivate;
        Win32Window.AddHook(top, hook);
        return hook;
    }

    static IntPtr OnMouseActivate(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_MOUSEACTIVATE) return IntPtr.Zero;
        handled = true;
        return new IntPtr(MA_NOACTIVATE);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT p);

    public static POINT CursorPosition()
    {
        POINT p;
        GetCursorPos(out p);
        return p;
    }

    public static void ExtendGlass(IntPtr h)
    {
        var m = new MARGINS();
        m.left = -1;
        m.right = -1;
        m.top = -1;
        m.bottom = -1;
        DwmExtendFrameIntoClientArea(h, ref m);
    }

    public static void AppBarNew(IntPtr h, uint callback)
    {
        var d = new APPBARDATA();
        d.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
        d.hWnd = h;
        d.uCallbackMessage = callback;
        SHAppBarMessage(ABM_NEW, ref d);
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    static extern bool SystemParametersInfoRect(uint action, uint param, ref RECT rect, uint flags);

    const uint SPI_SETWORKAREA = 0x2F;

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);

    [DllImport("user32.dll")]
    static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);

    public static RECT GetWorkArea(RECT monitor)
    {
        var handle = MonitorFromRect(ref monitor, 2);
        var info = new MONITORINFO();
        info.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
        GetMonitorInfoW(handle, ref info);
        return info.rcWork;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, UIntPtr wParam, IntPtr lParam, uint flags, uint timeout, out UIntPtr result);

    public static void SetWorkArea(RECT rect)
    {
        SystemParametersInfoRect(SPI_SETWORKAREA, 0, ref rect, 0);
        System.Threading.ThreadPool.QueueUserWorkItem(delegate
        {
            UIntPtr result;
            SendMessageTimeout(new IntPtr(0xFFFF), 0x1A, new UIntPtr(SPI_SETWORKAREA), IntPtr.Zero, 0x2, 1000, out result);
        });
    }

    public static void AppBarRemove(IntPtr h)
    {
        var d = new APPBARDATA();
        d.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
        d.hWnd = h;
        SHAppBarMessage(ABM_REMOVE, ref d);
    }

    // Strip along the chosen edge
    public static RECT EdgeRect(RECT rc, uint edge, int thickness)
    {
        if (edge == ABE_TOP) rc.bottom = rc.top + thickness;
        else if (edge == ABE_BOTTOM) rc.top = rc.bottom - thickness;
        else if (edge == ABE_LEFT) rc.right = rc.left + thickness;
        else rc.left = rc.right - thickness;
        return rc;
    }

    public static RECT AppBarSetPos(IntPtr h, uint edge, RECT monitor, int thickness)
    {
        var d = new APPBARDATA();
        d.cbSize = Marshal.SizeOf(typeof(APPBARDATA));
        d.hWnd = h;
        d.uEdge = edge;
        d.rc = EdgeRect(monitor, edge, thickness);

        SHAppBarMessage(ABM_QUERYPOS, ref d);
        d.rc = EdgeRect(d.rc, edge, thickness);

        SHAppBarMessage(ABM_SETPOS, ref d);
        return d.rc;
    }
}