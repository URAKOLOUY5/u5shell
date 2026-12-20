using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace u5shell;

public static class TrayMenus
{
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr h, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr h);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    const uint EVENT_OBJECT_SHOW = 0x8002;
    const int WS_EX_TOPMOST = 0x8;
    const int WS_EX_TRANSPARENT = 0x20;

    public static event Action Shown;

    static WinEventProc proc = OnShow;
    static IntPtr hook = IntPtr.Zero;
    static List<IntPtr> open = new List<IntPtr>();

    // Call just before forwarding the click. Only watch the last app clicked.
    public static void Watch(uint pid)
    {
        Stop();
        if (pid != 0) hook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, proc, pid, 0, 0);
    }

    public static void Stop()
    {
        if (hook != IntPtr.Zero) UnhookWinEvent(hook);
        hook = IntPtr.Zero;
        open.Clear();
    }

    // Stay below the first menu and its submenus will be above us too
    public static IntPtr Lowest()
    {
        open.RemoveAll(delegate(IntPtr h) { return !IsWindowVisible(h); });
        return open.Count > 0 ? open[0] : IntPtr.Zero;
    }

    static void OnShow(IntPtr hook, uint ev, IntPtr h, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || open.Contains(h) || !IsWindowVisible(h)) return;
        // Skip regular windows and click-through shadows
        var style = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
        if ((style & WS_EX_TOPMOST) == 0 || (style & WS_EX_TRANSPARENT) != 0) return;
        uint pid;
        GetWindowThreadProcessId(h, out pid);
        if (pid == (uint)Environment.ProcessId) return;
        open.Add(h);
        if (Shown != null) Shown();
    }
}