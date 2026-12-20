using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace u5shell;

public static class WindowsToasts
{
    public static Action<string> Log;

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr h, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);

    [DllImport("user32.dll")]
    static extern bool GetWindowBand(IntPtr h, out uint band);

    [DllImport("user32.dll")]
    static extern bool SetLayeredWindowAttributes(IntPtr h, uint color, byte alpha, uint flags);

    const uint EVENT_OBJECT_CREATE = 0x8000;
    const uint EVENT_OBJECT_SHOW = 0x8002;
    const uint EVENT_OBJECT_CLOAKED = 0x8017;
    const uint EVENT_OBJECT_UNCLOAKED = 0x8018;
    const int WS_EX_LAYERED = 0x80000;
    const int WS_EX_TRANSPARENT = 0x20;
    const uint LWA_ALPHA = 0x2;
    // Match the notification layer by class. The title is localized
    const uint ZBID_IMMERSIVE_NOTIFICATION = 4;
    const string WindowClass = "Windows.UI.Core.CoreWindow";

    static WinEventProc proc = OnEvent;
    static IntPtr created = IntPtr.Zero;
    static IntPtr cloaked = IntPtr.Zero;

    public static void Start()
    {
        if (created != IntPtr.Zero) return;
        //Windows creates it cloaked, so we can make it transparent before it shows
        created = SetWinEventHook(EVENT_OBJECT_CREATE, EVENT_OBJECT_SHOW, IntPtr.Zero, proc, 0, 0, 0);
        cloaked = SetWinEventHook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED, IntPtr.Zero, proc, 0, 0, 0);
        All(false);
    }

    // Explorer reuses this window when it comes back
    public static void Stop()
    {
        if (created == IntPtr.Zero) return;
        UnhookWinEvent(created);
        UnhookWinEvent(cloaked);
        created = IntPtr.Zero;
        cloaked = IntPtr.Zero;
        All(true);
    }

    static void All(bool visible)
    {
        var h = IntPtr.Zero;
        while ((h = FindWindowExW(IntPtr.Zero, h, WindowClass, null)) != IntPtr.Zero)
            if (IsToast(h)) Set(h, visible);
    }

    static void OnEvent(IntPtr hook, uint ev, IntPtr h, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || h == IntPtr.Zero) return;
        var cls = new StringBuilder(64);
        GetClassNameW(h, cls, 64);
        if (cls.ToString() == WindowClass && IsToast(h)) Set(h, false);
    }

    static bool IsToast(IntPtr h)
    {
        uint band;
        if (!GetWindowBand(h, out band) || band != ZBID_IMMERSIVE_NOTIFICATION) return false;
        int pid;
        GetWindowThreadProcessId(h, out pid);
        try
        {
            using (var p = Process.GetProcessById(pid)) return p.ProcessName == "ShellExperienceHost";
        }
        catch (Exception)
        {
            return false;
        }
    }

    static void Set(IntPtr h, bool visible)
    {
        var style = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
        var hidden = (style & WS_EX_LAYERED) != 0 && (style & WS_EX_TRANSPARENT) != 0;
        if (hidden != visible) return;
        if (visible)
        {
            SetLayeredWindowAttributes(h, 0, 255, LWA_ALPHA);
            Native.SetWindowLong(h, Native.GWL_EXSTYLE, style & ~(WS_EX_LAYERED | WS_EX_TRANSPARENT));
            return;
        }
        Native.SetWindowLong(h, Native.GWL_EXSTYLE, style | WS_EX_LAYERED | WS_EX_TRANSPARENT);
        var done = SetLayeredWindowAttributes(h, 0, 0, LWA_ALPHA);
        if (Log != null) Log("windows notifications: " + (done ? "window made invisible" : "could not be hidden"));
    }
}