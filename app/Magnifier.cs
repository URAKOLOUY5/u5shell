using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace u5shell;

public static class Magnifier
{
    delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public int x, y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int x, y;
    }

    [DllImport("magnification.dll")]
    static extern bool MagInitialize();

    [DllImport("magnification.dll")]
    static extern bool MagUninitialize();

    [DllImport("user32.dll")]
    static extern bool SetMagnificationDesktopMagnification(double level, int x, int y);

    // Undocumented smoothing API used by Windows Magnifier
    [DllImport("magnification.dll")]
    static extern bool MagSetFullscreenUseBitmapSmoothing(bool smooth);

    [DllImport("user32.dll")]
    static extern IntPtr SetWindowsHookExW(int id, HookProc proc, IntPtr module, uint thread);

    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr hook);

    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr w, IntPtr l);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string name);

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    static extern int GetMessageW(out MSG msg, IntPtr h, uint min, uint max);

    [DllImport("user32.dll")]
    static extern bool PeekMessageW(out MSG msg, IntPtr h, uint min, uint max, uint remove);

    [DllImport("user32.dll")]
    static extern bool PostThreadMessageW(uint thread, uint msg, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out POINT p);

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromPoint(POINT p, uint flags);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vk);

    [DllImport("user32.dll")]
    static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("dwmapi.dll")]
    static extern int DwmFlush();

    const uint ZoomMessage = 0x8001;
    const uint ResetMessage = 0x8002;
    const uint TickMessage = 0x8003;
    const uint SettingsMessage = 0x8004;
    const uint QuitMessage = 0x12;

    public const int Super = 1;
    public const int Ctrl = 2;
    public const int Alt = 4;
    public const int Shift = 8;

    public static Action<string> Log;

    // Read from [zoom] in config.ini
    static volatile bool enabled;
    static volatile int wheelMods = Ctrl | Alt;
    static double step = 1.25;
    static double max = 16;
    // Approximate time to approach the target, in ms
    static double glide = 60;
    static bool smoothing = true;

    static Thread thread;
    static volatile uint threadId;
    static Thread pacer;
    static readonly ManualResetEventSlim moving = new ManualResetEventSlim(false);
    static int tickPending;

    // Magnifier thread state
    static bool initialized;
    static double level = 1;
    static double target = 1;
    static long last;
    static double shownLevel = 1;
    static int shownX, shownY;
    static IntPtr hook;
    static HookProc proc;

    static volatile int ownWheel;

    public static void Use(bool on, string modifier, double zoomStep, double maxLevel, double glideTime, bool smooth)
    {
        var mods = 0;
        foreach (var t in modifier.ToLowerInvariant().Split(new char[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (t == "<super>") mods |= Super;
            else if (t == "<ctrl>") mods |= Ctrl;
            else if (t == "<alt>") mods |= Alt;
            else if (t == "<shift>") mods |= Shift;
            else if (Log != null) Log("zoom: not understood: modifier = " + modifier);
        }
        wheelMods = mods;
        step = Math.Clamp(zoomStep, 1.01, 4);
        max = Math.Clamp(maxLevel, 1.5, 50);
        glide = Math.Clamp(glideTime, 0, 1000);
        smoothing = smooth;
        enabled = on;
        Post(SettingsMessage, 0);
    }

    public static void Start()
    {
        if (thread != null) return;
        var ready = new ManualResetEventSlim(false);
        thread = new Thread(delegate() { Work(ready); });
        thread.IsBackground = true;
        thread.Name = "u5shell.Magnifier";
        thread.Priority = ThreadPriority.Highest;
        thread.Start();
        ready.Wait(2000);

        pacer = new Thread(Pace);
        pacer.IsBackground = true;
        pacer.Name = "u5shell.MagnifierPacer";
        pacer.Start();
    }

    public static void Stop()
    {
        if (thread == null) return;
        Post(QuitMessage, 0);
        thread.Join(1000);
        thread = null;
        threadId = 0;
    }

    // 120 units per wheel notch. Positive zooms in
    public static void Zoom(int delta)
    {
        if (enabled) Post(ZoomMessage, delta);
    }

    public static void Reset()
    {
        Post(ResetMessage, 0);
    }

    static void Post(uint message, int value)
    {
        var id = threadId;
        if (id != 0) PostThreadMessageW(id, message, new IntPtr(value), IntPtr.Zero);
    }

    //Return true when the helper should consume the wheel event
    public static bool FromHelper(int delta, int mods, int time)
    {
        if (!enabled || mods != wheelMods || mods == 0) return false;
        if (time != ownWheel) Wheel(delta, mods);
        return true;
    }

    static void Wheel(int delta, int mods)
    {
        // Don't open Start on Win release after zooming
        if ((mods & Super) != 0) WinKey.Used();
        Zoom(delta);
    }

    static int HeldMods()
    {
        var m = 0;
        if (GetAsyncKeyState(0x5B) < 0 || GetAsyncKeyState(0x5C) < 0) m |= Super;
        if (GetAsyncKeyState(0x11) < 0) m |= Ctrl;
        if (GetAsyncKeyState(0x12) < 0) m |= Alt;
        if (GetAsyncKeyState(0x10) < 0) m |= Shift;
        return m;
    }

    static void Work(ManualResetEventSlim ready)
    {
        try
        {
            // Use physical pixels across monitors
            SetThreadDpiAwarenessContext(new IntPtr(-4));
            MSG msg;
            PeekMessageW(out msg, IntPtr.Zero, 0, 0, 0);
            threadId = GetCurrentThreadId();
            proc = OnMouse;
            hook = SetWindowsHookExW(14, proc, GetModuleHandleW(null), 0);
            ready.Set();

            while (GetMessageW(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                if (msg.message == ZoomMessage) Change(Math.Clamp(target * Math.Pow(step, msg.wParam.ToInt64() / 120.0), 1, max));
                else if (msg.message == ResetMessage) Change(1);
                else if (msg.message == TickMessage)
                {
                    Interlocked.Exchange(ref tickPending, 0);
                    Tick();
                }
                else if (msg.message == SettingsMessage)
                {
                    if (initialized) MagSetFullscreenUseBitmapSmoothing(smoothing);
                    if (!enabled) Change(1);
                    else if (target > max) Change(max);
                }
            }
        }
        catch (Exception e)
        {
            if (Log != null) Log("zoom failed: " + e.Message);
        }
        finally
        {
            moving.Reset();
            if (hook != IntPtr.Zero) UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
            Close();
            ready.Set();
        }
    }

    // Sync with the display only while zoomed in
    static void Pace()
    {
        while (true)
        {
            moving.Wait();
            if (DwmFlush() != 0) Thread.Sleep(8);
            if (Interlocked.Exchange(ref tickPending, 1) == 0) Post(TickMessage, 0);
        }
    }

    static void Change(double to)
    {
        // Snap back to exactly 1x after zooming out
        if (to < 1.001) to = 1;
        target = to;
        if (to == 1 && level == 1) return;
        if (!initialized)
        {
            if (!MagInitialize())
            {
                if (Log != null) Log("zoom: Windows refused to start the magnification");
                target = 1;
                return;
            }
            initialized = true;
            MagSetFullscreenUseBitmapSmoothing(smoothing);
        }
        if (!moving.IsSet)
        {
            last = Stopwatch.GetTimestamp();
            moving.Set();
        }
    }

    //  Follow the pointer even if the hook missed a move
    static void Tick()
    {
        if (!initialized) return;
        var now = Stopwatch.GetTimestamp();
        var passed = (now - last) * 1000.0 / Stopwatch.Frequency;
        last = now;
        if (level != target)
        {
            // Keep zoom speed independent of refresh rate
            var left = glide > 0 ? Math.Exp(-passed / glide) : 0;
            level = target * Math.Pow(level / target, left);
            if (Math.Abs(Math.Log(level / target)) < 0.002) level = target;
        }
        if (level == 1 && target == 1)
        {
            moving.Reset();
            Close();
            return;
        }
        POINT p;
        if (GetCursorPos(out p)) Show(p);
    }

    // Zoom around the pointer so the click target stays under it
    static void Show(POINT p)
    {
        var x = (int)Math.Round(p.x * (1 - level));
        var y = (int)Math.Round(p.y * (1 - level));
        if (level == shownLevel && x == shownX && y == shownY) return;
        if (!SetMagnificationDesktopMagnification(level, x, y)) return;
        shownLevel = level;
        shownX = x;
        shownY = y;
    }

    static void Close()
    {
        level = 1;
        target = 1;
        if (!initialized) return;
        try
        {
            SetMagnificationDesktopMagnification(1, 0, 0);
            MagUninitialize();
        }
        catch (Exception e)
        {
            if (Log != null) Log("zoom failed: " + e.Message);
        }
        initialized = false;
        shownLevel = 1;
        shownX = 0;
        shownY = 0;
    }

    static IntPtr OnMouse(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            var message = w.ToInt32();
            // Apply movement immediately to avoid cursor lag
            if (message == 0x200 && initialized && level > 1)
            {
                POINT p;
                p.x = Marshal.ReadInt32(l);
                p.y = Marshal.ReadInt32(l, 4);
                // The next tick corrects for Windows clipping the cursor at the desktop edge
                if (MonitorFromPoint(p, 0) != IntPtr.Zero) Show(p);
            }
            else if (message == 0x20A && enabled && wheelMods != 0 && HeldMods() == wheelMods)
            {
                ownWheel = Marshal.ReadInt32(l, 16);
                Wheel((short)(Marshal.ReadInt32(l, 8) >> 16), wheelMods);
                return new IntPtr(1);
            }
        }
        return CallNextHookEx(hook, code, w, l);
    }
}