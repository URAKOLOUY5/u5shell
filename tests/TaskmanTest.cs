using System;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using u5shell;

static class TaskmanTest
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll")]
    static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32.dll")]
    static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint CreateWindowExW(int ex, string cls, string name, uint style, int x, int y, int w, int h,
        nint parent, nint menu, nint module, nint data);
    [DllImport("user32.dll")]
    static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")]
    static extern nint GetTaskmanWindow();
    [DllImport("user32.dll")]
    static extern nint SendMessageW(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")]
    static extern bool PeekMessageW(out MSG message, nint hwnd, uint min, uint max, uint remove);

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam, lParam;
        public uint time;
        public int x, y;
        public uint reserved;
    }

    static bool CheckStoreEvents(TaskHost receiver, nint host, nint tasks)
    {
        var shell = Native.RegisterWindowMessage("SHELLHOOK");
        var previousPid = StoreAppHost.HostPid;
        try
        {
            StoreAppHost.HostPid = Environment.ProcessId;
            var handled = false;
            receiver.OnMessage(tasks, shell, 1, tasks, ref handled);
            // Foreground launches activate the frame before CoreWindow appears
            foreach (var code in new[] { 0x11, 0x13, 0x26 })
            {
                receiver.OnMessage(tasks, shell, code, tasks, ref handled);
                if (!PeekMessageW(out var msg, host, shell, shell, 1) ||
                    msg.wParam != code || msg.lParam != tasks) return false;
            }
            StoreAppHost.HostPid = Environment.ProcessId + 1;
            receiver.OnMessage(tasks, shell, 0x11, tasks, ref handled);
            return !PeekMessageW(out _, host, shell, shell, 1);
        }
        finally { StoreAppHost.HostPid = previousPid; }
    }

    // Match the TaskHost and WindowOpened hook order. Use a private test HWND so the desktop shell stays untouched.
    public static bool CheckHookResult()
    {
        var window = new Window { ShowInTaskbar = false, ShowActivated = false };
        try
        {
            uint shell = Native.RegisterWindowMessage("SHELLHOOK");
            nint hwnd = Win32Window.Handle(window);
            if (hwnd == 0 || shell == 0) throw new InvalidOperationException("Win32 window required");
            Win32Properties.CustomWndProcHookCallback task = delegate(nint h, uint msg, nint w, nint l, ref bool handled)
            {
                if (msg != shell || w != 5) return 0;
                handled = true;
                return 1;
            };
            Win32Window.AddHook(window, task);
            if (SendMessageW(hwnd, shell, 5, 0) != 1) return false;
            window.RaiseEvent(new RoutedEventArgs(Window.WindowOpenedEvent));
            if (TextOptions.GetTextRenderingMode(window) != TextRenderingMode.Antialias)
                throw new InvalidOperationException("Transparent windows need grayscale text antialiasing");
            if (SendMessageW(hwnd, shell, 5, 0) != 1) return false;
            var focus = Native.RefuseFocus(window);
            if (SendMessageW(hwnd, 0x84, 0, 0) != -1) return false; // HTTRANSPARENT
            if (SendMessageW(hwnd, 0x21, 0, 0) != 3) return false; // MA_NOACTIVATE
            Win32Window.RemoveHook(window, focus);
            Win32Window.RemoveHook(window, task);
            return SendMessageW(hwnd, shell, 5, 0) == 0;
        }
        finally { window.Close(); }
    }

    public static bool Run()
    {
        nint desktop = CreateDesktopW("u5shell-test-" + Guid.NewGuid(), 0, 0, 0, 0x1ff, 0);
        if (desktop == 0) return false;
        bool passed = false;
        var thread = new Thread(() =>
        {
            if (!SetThreadDesktop(desktop) || GetTaskmanWindow() != 0) return;
            nint host = CreateWindowExW(0, "Static", "", 0x80000000, 0, 0, 0, 0, 0, 0, 0, 0);
            nint tasks = CreateWindowExW(0, "Static", "", 0x80000000, 0, 0, 0, 0, 0, 0, 0, 0);
            try
            {
                var receiver = new TaskHost();
                passed = host != 0 && tasks != 0 &&
                    receiver.EnsureTaskman(host, 0) && GetTaskmanWindow() == host &&
                    !receiver.EnsureTaskman(tasks, 0) && GetTaskmanWindow() == host &&
                    !receiver.EnsureTaskman(tasks, Environment.ProcessId + 1) && GetTaskmanWindow() == host &&
                    receiver.EnsureTaskman(tasks, Environment.ProcessId) && GetTaskmanWindow() == tasks &&
                    receiver.EnsureTaskman(tasks, Environment.ProcessId) &&
                    CheckStoreEvents(receiver, host, tasks);
            }
            finally
            {
                DestroyWindow(tasks);
                DestroyWindow(host);
            }
        });
        thread.Start();
        thread.Join();
        CloseDesktop(desktop);
        return passed;
    }
}
