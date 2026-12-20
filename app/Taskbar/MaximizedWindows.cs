using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Threading;

namespace u5shell;

public static class MaximizedWindows
{
    public static event Action Changed;

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    delegate bool EnumProc(IntPtr h, IntPtr l);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumProc p, IntPtr l);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool IsZoomed(IntPtr h);

    [DllImport("user32.dll")]
    static extern IntPtr GetAncestor(IntPtr h, uint flags);

    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr h, int index);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(IntPtr h, StringBuilder name, int size);

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);

    const uint EVENT_SYSTEM_MINIMIZESTART = 0x16;
    const uint EVENT_SYSTEM_MINIMIZEEND = 0x17;
    const uint EVENT_OBJECT_DESTROY = 0x8001;
    const uint EVENT_OBJECT_HIDE = 0x8003;
    const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    // Switching virtual desktops sends this too
    const uint EVENT_OBJECT_CLOAKED = 0x8017;
    const uint EVENT_OBJECT_UNCLOAKED = 0x8018;
    const uint WINEVENT_SKIPOWNPROCESS = 0x2;
    const int OBJID_WINDOW = 0;
    const uint GA_ROOT = 2;
    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x80;
    const int DWMWA_CLOAKED = 14;

    static WinEventProc proc = OnEvent;
    static List<IntPtr> hooks = new List<IntPtr>();
    static HashSet<string> screens = new HashSet<string>();
    static bool pending;
    static readonly uint ownPid = (uint)Environment.ProcessId;

    public static void Start()
    {
        if (hooks.Count > 0) return;
        // Maximize and restore show up as bounds changes
        Hook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND);
        Hook(EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE);
        Hook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE);
        Hook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED);
        screens = Find();
    }

    public static void Stop()
    {
        foreach (var h in hooks)
            UnhookWinEvent(h);
        hooks.Clear();
    }

    static void Hook(uint min, uint max)
    {
        var h = SetWinEventHook(min, max, IntPtr.Zero, proc, 0, 0, WINEVENT_SKIPOWNPROCESS);
        if (h != IntPtr.Zero) hooks.Add(h);
    }

    // Include inactive maximized windows
    public static bool On(ScreenInfo screen)
    {
        return screens.Contains(screen.DeviceName);
    }

    static void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        //Ignore mouse and caret movement. Only top-level windows matter here
        if (idObject != OBJID_WINDOW || idChild != 0 || hwnd == IntPtr.Zero) return;
        if (ev != EVENT_OBJECT_DESTROY && GetAncestor(hwnd, GA_ROOT) != hwnd) return;
        // Batch drag events once per dispatcher cycle
        if (pending) return;
        pending = true;
        Dispatcher.UIThread.Post(Check, DispatcherPriority.Background);
    }

    static void Check()
    {
        pending = false;
        var now = Find();
        if (now.SetEquals(screens)) return;
        screens = now;
        if (Changed != null) Changed();
    }

    static HashSet<string> Find()
    {
        var found = new HashSet<string>();
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (Counts(h)) found.Add(ScreenService.DeviceNameFromWindow(h));
            return true;
        }, IntPtr.Zero);
        return found;
    }

    static bool Counts(IntPtr h)
    {
        if (!IsWindowVisible(h) || IsIconic(h) || !IsZoomed(h)) return false;
        if ((GetWindowLong(h, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0) return false;
        int cloaked;
        if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return false;
        uint pid;
        GetWindowThreadProcessId(h, out pid);
        if (pid == ownPid) return false;
        var name = new StringBuilder(32);
        GetClassNameW(h, name, name.Capacity);
        var c = name.ToString();
        return c != "Progman" && c != "WorkerW" && c != "Shell_TrayWnd" && c != "Shell_SecondaryTrayWnd";
    }
}