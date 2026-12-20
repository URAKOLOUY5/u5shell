using System;
using System.Runtime.InteropServices;
using System.Text;

namespace u5shell;

public static class Fullscreen
{
    public static event Action Changed;

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr h, out RECT r);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(IntPtr h, StringBuilder name, int size);

    const uint EVENT_SYSTEM_FOREGROUND = 0x3;
    const uint EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    const int OBJID_WINDOW = 0;

    static WinEventProc proc = OnEvent;
    static IntPtr foregroundHook;
    static IntPtr moveHook;
    static uint movePid;
    static IntPtr last;
    static readonly uint ownPid = (uint)Environment.ProcessId;

    public static void Start()
    {
        if (foregroundHook != IntPtr.Zero) return;
        foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, proc, 0, 0, 0);
        Follow(GetForegroundWindow());
    }

    public static void Stop()
    {
        if (foregroundHook != IntPtr.Zero) UnhookWinEvent(foregroundHook);
        if (moveHook != IntPtr.Zero) UnhookWinEvent(moveHook);
        foregroundHook = moveHook = IntPtr.Zero;
        movePid = 0;
    }

    static void OnEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (ev == EVENT_SYSTEM_FOREGROUND)
        {
            Follow(hwnd);
            return;
        }
        //  F11 can change the bounds without changing focus
        if (idObject == OBJID_WINDOW && hwnd == GetForegroundWindow()) Raise();
    }

    // Watch moves only in the foreground process
    static void Follow(IntPtr hwnd)
    {
        uint pid;
        GetWindowThreadProcessId(hwnd, out pid);
        if (pid != movePid)
        {
            if (moveHook != IntPtr.Zero) UnhookWinEvent(moveHook);
            moveHook = pid == 0 || pid == ownPid ? IntPtr.Zero : SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, proc, pid, 0, 0);
            movePid = pid;
        }
        Raise();
    }

    static void Raise()
    {
        var now = Window();
        if (now == last) return;
        last = now;
        if (Changed != null) Changed();
    }

    // Foreground window if it fills a screen
    static IntPtr Window()
    {
        var h = GetForegroundWindow();
        if (h == IntPtr.Zero || !IsWindowVisible(h) || IsIconic(h)) return IntPtr.Zero;
        uint pid;
        GetWindowThreadProcessId(h, out pid);
        if (pid == ownPid) return IntPtr.Zero;
        var name = new StringBuilder(64);
        GetClassNameW(h, name, name.Capacity);
        var c = name.ToString();
        //  Skip the desktop. It covers every screen
        if (c == "Progman" || c == "WorkerW" || c == "Shell_TrayWnd") return IntPtr.Zero;
        RECT r;
        if (!GetWindowRect(h, out r)) return IntPtr.Zero;
        foreach (var s in ScreenService.All)
            if (Covers(r, s)) return h;
        return IntPtr.Zero;
    }

    static bool Covers(RECT r, ScreenInfo s)
    {
        return r.left <= s.Left && r.top <= s.Top && r.right >= s.Right && r.bottom >= s.Bottom;
    }

    // Fullscreen on any monitor
    public static bool Active
    {
        get { return last != IntPtr.Zero; }
    }

    // Fullscreen window on this monitor
    public static IntPtr Over(ScreenInfo s)
    {
        RECT r;
        if (last == IntPtr.Zero || !GetWindowRect(last, out r) || !Covers(r, s)) return IntPtr.Zero;
        return last;
    }
}