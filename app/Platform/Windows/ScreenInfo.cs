using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace u5shell;

public class ScreenInfo
{
    public string DeviceName;
    public PixelRect Bounds;
    public PixelRect WorkingArea;
    public bool Primary;
    public double Scaling;

    public bool SameDisplay(ScreenInfo other)
    {
        return DeviceName == other.DeviceName && Bounds == other.Bounds &&
               Primary == other.Primary && Scaling == other.Scaling;
    }

    public int Left { get { return Bounds.X; } }
    public int Top { get { return Bounds.Y; } }
    public int Right { get { return Bounds.Right; } }
    public int Bottom { get { return Bounds.Bottom; } }
    public int Width { get { return Bounds.Width; } }
    public int Height { get { return Bounds.Height; } }
    public int WorkLeft { get { return WorkingArea.X; } }
    public int WorkTop { get { return WorkingArea.Y; } }
    public int WorkRight { get { return WorkingArea.Right; } }
    public int WorkBottom { get { return WorkingArea.Bottom; } }
    public int WorkWidth { get { return WorkingArea.Width; } }
    public int WorkHeight { get { return WorkingArea.Height; } }
}

public static class ScreenService
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFOEX info);

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);

    static string DeviceOf(IntPtr monitor)
    {
        if (monitor == IntPtr.Zero) return "";
        var mi = new MONITORINFOEX();
        mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
        if (!GetMonitorInfoW(monitor, ref mi)) return "";
        return mi.szDevice ?? "";
    }

    public static string DeviceNameFromWindow(IntPtr hwnd)
    {
        return DeviceOf(MonitorFromWindow(hwnd, 2));
    }

    public static string DeviceNameFromRect(int left, int top, int right, int bottom)
    {
        var r = new RECT();
        r.left = left;
        r.top = top;
        r.right = right;
        r.bottom = bottom;
        return DeviceOf(MonitorFromRect(ref r, 2));
    }

    public static event Action Changed;
    static Window probe;
    static List<ScreenInfo> screens = new List<ScreenInfo>();

    static void EnsureProbe()
    {
        if (probe != null) return;
        probe = new Window();
        probe.ShowInTaskbar = false;
        probe.ShowActivated = false;
        probe.WindowDecorations = WindowDecorations.None;
        Win32Window.AddHook(probe, OnSettingChange);
        probe.Screens.Changed += delegate
        {
            Dispatcher.UIThread.Post(() => Changed?.Invoke());
        };
    }

    static IntPtr OnSettingChange(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const uint WM_SETTINGCHANGE = 0x1A;
        if (msg == WM_SETTINGCHANGE) Dispatcher.UIThread.Post(Backdrop.RefreshTransparency);
        return IntPtr.Zero;
    }

    public static List<ScreenInfo> All
    {
        get
        {
            EnsureProbe();
            Refresh();
            return screens;
        }
    }

    public static void Refresh()
    {
        EnsureProbe();
        var list = new List<ScreenInfo>();
        foreach (var s in probe.Screens.All)
        {
            var info = new ScreenInfo();
            info.Bounds = s.Bounds;
            info.WorkingArea = s.WorkingArea;
            info.Primary = s.IsPrimary;
            info.Scaling = s.Scaling;
            info.DeviceName = "";
            var handle = s.TryGetPlatformHandle();
            if (handle != null && handle.Handle != IntPtr.Zero)
            {
                var mi = new MONITORINFOEX();
                mi.cbSize = Marshal.SizeOf(typeof(MONITORINFOEX));
                if (GetMonitorInfoW(handle.Handle, ref mi))
                {
                    info.DeviceName = mi.szDevice ?? "";
                    info.Primary = (mi.dwFlags & 1) != 0;
                }
            }
            list.Add(info);
        }
        screens = list;
    }
}