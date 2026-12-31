using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

public class TaskWindow
{
    public WindowInfo Info;
    public bool Attention;
    public long LastActive;

    RECT animationButton;
    long animationUntil;

    internal void SetAnimationButton(RECT button)
    {
        // ShowWindowAsync can trigger repeated rectangle requests after the click returns.
        animationButton = button;
        animationUntil = Environment.TickCount64 + 1000;
    }

    internal bool TryAnimationButton(long now, out RECT button)
    {
        button = animationButton;
        return now < animationUntil && button.right > button.left && button.bottom > button.top;
    }
}

public class TaskHost
{
    public static TaskHost Instance = new TaskHost();

    public event Action Changed;
    public Action<string> Log;
    public List<TaskWindow> Windows = new List<TaskWindow>();
    public List<PinnedApp> Pins = new List<PinnedApp>();
    public List<TasksWidget> Widgets = new List<TasksWidget>();
    public IntPtr Active = IntPtr.Zero;
    //Keep the last app active while a shell menu has focus
    public bool MenuOpen;

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr h, int idObject, int idChild, uint thread, uint time);

    // Windows reads 16-bit coordinates here despite the documented 32-bit RECT
    [StructLayout(LayoutKind.Sequential)]
    struct SHELLHOOKINFO
    {
        public IntPtr hwnd;
        public short left;
        public short top;
        public short right;
        public short bottom;
    }

    [DllImport("user32.dll")]
    static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint tid, uint flags);

    [DllImport("user32.dll")]
    static extern bool UnhookWinEvent(IntPtr hook);

    [DllImport("user32.dll")]
    static extern bool RegisterShellHookWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool DeregisterShellHookWindow(IntPtr h);

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetTaskmanWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern IntPtr GetTaskmanWindow();

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr h);

    [DllImport("user32.dll")]
    static extern IntPtr GetAncestor(IntPtr h, uint flags);

    [DllImport("user32.dll")]
    static extern bool ShowWindowAsync(IntPtr h, int cmd);

    [DllImport("user32.dll")]
    static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    delegate bool ChildProc(IntPtr h, IntPtr l);

    [DllImport("user32.dll")]
    static extern bool EnumChildWindows(IntPtr parent, ChildProc proc, IntPtr l);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(IntPtr h, System.Text.StringBuilder name, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool TerminateProcess(IntPtr process, uint code);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    struct MINIMIZEDMETRICS
    {
        public int cbSize;
        public int iWidth;
        public int iHorzGap;
        public int iVertGap;
        public int iArrange;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    static extern bool SystemParametersInfoMinimized(uint action, uint size, ref MINIMIZEDMETRICS metrics, uint flags);

    const uint SPI_GETMINIMIZEDMETRICS = 0x2B;
    const uint SPI_SETMINIMIZEDMETRICS = 0x2C;
    const int ARW_HIDE = 8;
    const uint EVENT_SYSTEM_FOREGROUND = 0x3;
    const uint EVENT_SYSTEM_MOVESIZEEND = 0xB;
    const uint EVENT_SYSTEM_MINIMIZESTART = 0x16;
    const uint EVENT_SYSTEM_MINIMIZEEND = 0x17;
    const uint EVENT_OBJECT_CLOAKED = 0x8017;
    const uint EVENT_OBJECT_UNCLOAKED = 0x8018;
    const int HSHELL_GETMINRECT = 5;
    const int HSHELL_REDRAW = 6;
    const int HSHELL_TASKMAN = 7;
    const int HSHELL_FLASH = 0x8006;
    const int SW_MAXIMIZE = 3;
    const int SW_MINIMIZE = 6;
    const int SW_RESTORE = 9;
    const uint WM_CLOSE = 0x10;

    Window host;
    IntPtr hwnd = IntPtr.Zero;
    IntPtr storeTaskman;
    readonly uint shellMessage = Native.RegisterWindowMessage("SHELLHOOK");
    WinEventProc proc;
    List<IntPtr> hooks = new List<IntPtr>();
    Dispatcher dispatcher;
    AutoResetEvent wake = new AutoResetEvent(false);
    volatile bool running;
    HashSet<IntPtr> staleIcons = new HashSet<IntPtr>();
    long clock;
    //  Skip usage counts for windows already open at startup
    bool merged;

    public void Start()
    {
        if (running) return;
        running = true;
        dispatcher = Dispatcher.UIThread;
        HideMinimized();

        var w = new Window();
        w.WindowDecorations = WindowDecorations.None;
        w.CanResize = false;
        w.ShowInTaskbar = false;
        w.ShowActivated = false;
        w.Topmost = false;
        w.Background = Brushes.Transparent;
        w.TransparencyLevelHint = new WindowTransparencyLevel[] { WindowTransparencyLevel.Transparent };
        w.WindowStartupLocation = WindowStartupLocation.Manual;
        w.Width = 1;
        w.Height = 1;
        w.Opacity = 0;
        w.Position = new PixelPoint(-20000, -20000);
        Win32Properties.CustomWindowStylesCallback styleHook = delegate(uint style, uint ex) { return new ValueTuple<uint, uint>(style, ex | (uint)Native.WS_EX_TOOLWINDOW | (uint)Native.WS_EX_NOACTIVATE); };
        Win32Properties.CustomWndProcHookCallback messageHook = OnMessage;
        Win32Properties.AddWindowStylesCallback(w, styleHook);
        Win32Window.AddHook(w, messageHook);
        w.Closed += delegate
        {
            Win32Window.RemoveHook(w, messageHook);
            Win32Properties.RemoveWindowStylesCallback(w, styleHook);
            if (host == w)
            {
                host = null;
                hwnd = IntPtr.Zero;
            }
        };
        host = w;
        w.Show();
        hwnd = Win32Window.Handle(w);
        w.Hide();
        if (!EnsureTaskman(hwnd, StoreAppHost.HostPid) && Log != null)
            Log("tasks: no minimize animation to buttons, task manager window " + GetTaskmanWindow());
        if (!RegisterShellHookWindow(hwnd) && Log != null) Log("tasks: shell hook failed");

        proc = new WinEventProc(OnWinEvent);
        Hook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND);
        Hook(EVENT_SYSTEM_MOVESIZEEND, EVENT_SYSTEM_MOVESIZEEND);
        Hook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND);
        Hook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED);

        var worker = new Thread(Work);
        worker.IsBackground = true;
        worker.Name = "u5shell.Tasks";
        worker.Start();
    }

    //Only the task manager gets HSHELL_GETMINRECT. ShellAppRuntime can take over on startup or restart.
    internal bool EnsureTaskman(IntPtr target, int storeHostPid)
    {
        if (target == IntPtr.Zero) return false;
        var current = GetTaskmanWindow();
        if (current == target) return true;
        if (current != IntPtr.Zero)
        {
            // Leave Explorer and other task managers alone
            if (storeHostPid == 0) return false;
            GetWindowThreadProcessId(current, out var pid);
            if (pid != storeHostPid || GetTaskmanWindow() != current) return false;
            if (!SetTaskmanWindow(IntPtr.Zero)) return false;
        }
        if (SetTaskmanWindow(target))
        {
            storeTaskman = current;
            return true;
        }
        if (current != IntPtr.Zero && GetTaskmanWindow() == IntPtr.Zero)
            SetTaskmanWindow(current);
        return false;
    }

    // Explorer clears this flag on exit. Set it again for shell events and to hide minimized title bars.
    static void HideMinimized()
    {
        var m = new MINIMIZEDMETRICS();
        m.cbSize = Marshal.SizeOf(typeof(MINIMIZEDMETRICS));
        if (!SystemParametersInfoMinimized(SPI_GETMINIMIZEDMETRICS, (uint)m.cbSize, ref m, 0) || (m.iArrange & ARW_HIDE) != 0) return;
        m.iArrange |= ARW_HIDE;
        SystemParametersInfoMinimized(SPI_SETMINIMIZEDMETRICS, (uint)m.cbSize, ref m, 0);
    }

    void Hook(uint min, uint max)
    {
        hooks.Add(SetWinEventHook(min, max, IntPtr.Zero, proc, 0, 0, 0));
    }

    // Show pin changes immediately
    public void Reload()
    {
        wake.Set();
    }

    public void Stop()
    {
        if (!running) return;
        running = false;
        wake.Set();
        foreach (var hook in hooks)
            UnhookWinEvent(hook);
        hooks.Clear();
        if (hwnd != IntPtr.Zero)
        {
            DeregisterShellHookWindow(hwnd);
            if (GetTaskmanWindow() == hwnd) SetTaskmanWindow(IntPtr.Zero);
        }
        storeTaskman = IntPtr.Zero;
        if (host != null) host.Close();
        Windows.Clear();
    }

    void OnWinEvent(IntPtr hook, uint ev, IntPtr h, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0) return;
        if (ev == EVENT_SYSTEM_FOREGROUND) UpdateActive();
        wake.Set();
    }

    internal IntPtr OnMessage(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != shellMessage) return IntPtr.Zero;
        var code = (int)(wParam.ToInt64() & 0xFFFF);
        // ShellAppRuntime needs frame activation (0x13) to attach a UWP CoreWindow
        if (code is 0x11 or 0x13 or 0x26 && storeTaskman != IntPtr.Zero && GetTaskmanWindow() == h)
        {
            GetWindowThreadProcessId(storeTaskman, out var pid);
            if (pid != 0 && pid == StoreAppHost.HostPid)
                PostMessageW(storeTaskman, msg, wParam, lParam);
        }
        if (code == HSHELL_GETMINRECT)
        {
            var info = (SHELLHOOKINFO)Marshal.PtrToStructure(lParam, typeof(SHELLHOOKINFO));
            if (!ButtonRect(info.hwnd, Environment.TickCount64, out var button)) return IntPtr.Zero;
            info.left = (short)button.left;
            info.top = (short)button.top;
            info.right = (short)button.right;
            info.bottom = (short)button.bottom;
            Marshal.StructureToPtr(info, lParam, false);
            handled = true;
            return new IntPtr(1);
        }
        if (code == HSHELL_TASKMAN)
        {
            WinKey.FromShell();
            handled = true;
            return new IntPtr(1);
        }
        if (code == HSHELL_FLASH)
        {
            var w = Find(lParam);
            if (w != null && lParam != Active && !w.Attention)
            {
                w.Attention = true;
                Raise();
            }
            return IntPtr.Zero;
        }
        if (code == HSHELL_REDRAW)
            lock (staleIcons)
                staleIcons.Add(lParam);
        wake.Set();
        return IntPtr.Zero;
    }

    internal bool ButtonRect(IntPtr h, long now, out RECT rect)
    {
        var target = Find(h);
        if (target != null && target.TryAnimationButton(now, out rect)) return true;
        var screen = WindowList.ScreenOf(h);
        foreach (var w in Widgets)
            if (w.ScreenName == screen && w.ButtonRect(h, out rect)) return true;
        foreach (var w in Widgets)
            if (w.ButtonRect(h, out rect)) return true;
        rect = new RECT();
        return false;
    }

    public TaskWindow Find(IntPtr h)
    {
        foreach (var w in Windows)
            if (w.Info.Handle == h) return w;
        return null;
    }

    bool updatePending;

    public void Raise()
    {
        if (updatePending) return;
        updatePending = true;
        Dispatcher.UIThread.Post(delegate
        {
            updatePending = false;
            Changed?.Invoke();
        });
    }

    void UpdateActive()
    {
        if (MenuOpen) return;
        var h = GetForegroundWindow();
        var w = Find(h);
        if (w == null) w = Find(GetAncestor(h, 3));
        // A minimized window can still own the foreground
        if (w != null && IsIconic(w.Info.Handle)) w = null;
        var active = w == null ? IntPtr.Zero : w.Info.Handle;
        if (active == Active) return;
        Active = active;
        if (w != null)
        {
            w.Attention = false;
            w.LastActive = ++clock;
        }
        Raise();
    }

    //  Refresh on events and occasionally check for missed ones
    void Work()
    {
        var icons = new Dictionary<IntPtr, IImage>();
        byte[] pinData = null;
        while (running)
        {
            try
            {
                lock (staleIcons)
                {
                    foreach (var h in staleIcons)
                        icons.Remove(h);
                    staleIcons.Clear();
                }
                var data = PinnedApps.ReadRaw();
                if (pinData == null || !data.AsSpan().SequenceEqual(pinData))
                {
                    pinData = data;
                    var pins = PinnedApps.Load(data);
                    dispatcher.Post(new Action(delegate { SetPins(pins); }));
                }
                var list = WindowList.Enumerate(icons);
                icons.Clear();
                foreach (var w in list)
                    if (w.Icon != null) icons[w.Handle] = w.Icon;
                dispatcher.Post(new Action(delegate { Merge(list); }));
            }
            catch (Exception e)
            {
                if (Log != null) Log("tasks ERR " + e.Message);
            }
            Thread.Sleep(50);
            wake.WaitOne(3000);
        }
    }

    void SetPins(List<PinnedApp> pins)
    {
        if (!running) return;
        Pins = pins;
        Raise();
    }

    // Keep windows in creation order
    void Merge(List<WindowInfo> list)
    {
        if (!running) return;
        if (GetTaskmanWindow() != hwnd && EnsureTaskman(hwnd, StoreAppHost.HostPid))
        {
            HideMinimized();
            Log?.Invoke("tasks: restored minimize animation to buttons");
        }
        var found = new Dictionary<IntPtr, WindowInfo>();
        foreach (var w in list)
            found[w.Handle] = w;

        var changed = false;
        for (var i = Windows.Count - 1; i >= 0; i--)
        {
            WindowInfo now;
            if (!found.Remove(Windows[i].Info.Handle, out now))
            {
                Windows.RemoveAt(i);
                changed = true;
                continue;
            }
            var old = Windows[i].Info;
            if (old.Title != now.Title || old.Icon != now.Icon || old.Minimized != now.Minimized || old.Screen != now.Screen || old.AppId != now.AppId || old.ShellId != now.ShellId) changed = true;
            Windows[i].Info = now;
        }

        foreach (var w in list)
        {
            if (!found.ContainsKey(w.Handle)) continue;
            // Count a launch only for the app's first window
            var id = w.ShellId.Length > 0 ? w.ShellId : w.AppId;
            if (!Windows.Exists(delegate(TaskWindow x) { return x.Info.ShellId == w.ShellId; }) && (merged || Usage.Of(id) == 0)) Usage.Add(id);
            var t = new TaskWindow();
            t.Info = w;
            Windows.Add(t);
            changed = true;
        }

        merged = true;
        if (changed) Raise();
        UpdateActive();
    }

    // Toggle a single window. For a group, cycle from the last used window.
    public void Click(List<TaskWindow> group, TasksWidget source)
    {
        var active = ShowDesktop.Shown ? -1 : group.FindIndex(delegate(TaskWindow w) { return w.Info.Handle == Active; });
        if (active >= 0 && group.Count == 1)
        {
            source.TargetButton(group[0]);
            Minimize(group[0]);
            return;
        }
        var target = active >= 0 ? group[(active + 1) % group.Count] : Latest(group);
        source.TargetButton(target);
        Switcher.Activate(target.Info.Handle);
    }

    public static TaskWindow Latest(List<TaskWindow> group)
    {
        var best = group[0];
        foreach (var w in group)
            if (w.LastActive > best.LastActive) best = w;
        return best;
    }

    public void Minimize(TaskWindow w)
    {
        if (!ElevatedHelper.Minimize(w.Info.Handle)) ShowWindowAsync(w.Info.Handle, SW_MINIMIZE);
    }

    public void Restore(TaskWindow w)
    {
        if (!ElevatedHelper.Restore(w.Info.Handle)) ShowWindowAsync(w.Info.Handle, SW_RESTORE);
        Switcher.Activate(w.Info.Handle);
    }

    public void Maximize(TaskWindow w)
    {
        if (!ElevatedHelper.Maximize(w.Info.Handle)) ShowWindowAsync(w.Info.Handle, SW_MAXIMIZE);
        Switcher.Activate(w.Info.Handle);
    }

    public void CloseWindow(TaskWindow w)
    {
        if (!ElevatedHelper.Close(w.Info.Handle)) PostMessageW(w.Info.Handle, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    // End task kills the process immediately. Never use the elevated helper here or any app could kill an admin process.
    public void EndTask(List<TaskWindow> windows)
    {
        var ended = new HashSet<uint>();
        foreach (var w in windows)
        {
            var pid = ProcessOf(w.Info.Handle);
            if (pid == 0 || pid == Environment.ProcessId || !ended.Add(pid)) continue;
            var p = OpenProcess(0x0001, false, pid);
            if (p == IntPtr.Zero)
            {
                if (Log != null) Log("tasks: cannot end " + w.Info.AppName + ", error " + Marshal.GetLastWin32Error());
                continue;
            }
            if (!TerminateProcess(p, 1) && Log != null) Log("tasks: " + w.Info.AppName + " not ended, error " + Marshal.GetLastWin32Error());
            CloseHandle(p);
        }
    }

    //  For Store apps the inner window belongs to the app. Windows owns the frame.
    static uint ProcessOf(IntPtr h)
    {
        uint frame;
        GetWindowThreadProcessId(h, out frame);
        uint app = 0;
        EnumChildWindows(h, delegate(IntPtr child, IntPtr l)
        {
            var name = new System.Text.StringBuilder(64);
            GetClassNameW(child, name, name.Capacity);
            if (name.ToString() != "Windows.UI.Core.CoreWindow") return true;
            uint pid;
            GetWindowThreadProcessId(child, out pid);
            if (pid != frame) app = pid;
            return app == 0;
        }, IntPtr.Zero);
        return app != 0 ? app : frame;
    }

    public void NewInstance(TaskWindow w)
    {
        if (w.Info.Packaged && w.Info.AppId.Length > 0) Launcher.StoreApp(w.Info.AppId, "");
        else Launcher.Open(w.Info.Path, "", "", false);
    }
}
