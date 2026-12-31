using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using u5shell;

static class TaskmanTest
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);
    [DllImport("user32.dll", SetLastError = true)]
    static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32.dll")]
    static extern bool CloseDesktop(nint desktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern nint CreateWindowExW(int ex, string cls, string name, uint style, int x, int y, int w, int h,
        nint parent, nint menu, nint module, nint data);
    [DllImport("user32.dll")]
    static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32.dll")]
    static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")]
    static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")]
    static extern bool IsZoomed(nint hwnd);
    [DllImport("user32.dll")]
    static extern nint GetWindow(nint hwnd, int command);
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

    // The native test process uses its own desktop for its entire lifetime.
    public static void IsolateDesktop(Action run)
    {
        var desktop = CreateDesktopW("u5shell-native-" + Guid.NewGuid(), 0, 0, 0, 0x1ff, 0);
        if (desktop == 0) throw new System.ComponentModel.Win32Exception();
        var thread = new Thread(() =>
        {
            if (!SetThreadDesktop(desktop)) throw new System.ComponentModel.Win32Exception();
            run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        CloseDesktop(desktop);
    }

    // Let Win32 activation and compositor frames run even on a cold startup.
    static void WaitFor(Func<bool> ready, string failure)
    {
        using var timeout = new CancellationTokenSource(2000);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        timer.Tick += delegate { if (ready()) timeout.Cancel(); };
        timer.Start();
        try { Dispatcher.UIThread.MainLoop(timeout.Token); }
        finally { timer.Stop(); }
        if (!ready()) throw new Exception(failure);
    }

    public static void CheckDesktopReveal()
    {
        var screens = ScreenService.All;
        var views = new List<Window>();
        var first = CreateWindowExW(0, "Static", "Front", 0x00CF0000, 20, 20, 400, 270, 0, 0, 0, 0);
        var second = CreateWindowExW(0, "Static", "Behind", 0x00CF0000, 10, 10, 400, 270, 0, 0, 0, 0);
        var minimized = CreateWindowExW(0, "Static", "Minimized", 0x00CF0000, 30, 30, 200, 150, 0, 0, 0, 0);
        try
        {
            ShowWindow(minimized, 7);
            ShowWindow(second, 3);
            ShowWindow(first, 1);
            if (screens.Count == 0 || !Native.GetWindowRect(first, out var before)) throw new Exception("Test desktop not ready");
            foreach (var screen in screens)
                views.Add(ShowDesktop.Add(screen, new Border { Background = Brushes.Teal }, null));

            void CheckApps()
            {
                if (!Native.GetWindowRect(first, out var after) || !before.Equals(after) || IsIconic(first) ||
                    !IsZoomed(second) || !IsIconic(minimized) || GetWindow(first, 2) != second)
                    throw new Exception("Desktop reveal changed app bounds, state or stacking");
            }

            ShowDesktop.Peek(true);
            for (var i = 0; i < screens.Count; i++)
            {
                var screen = screens[i];
                var h = Win32Window.Handle(views[i]);
                if (!Native.IsWindowVisible(h) || !Native.GetWindowRect(h, out var r) || r.left != screen.Left ||
                    r.top != screen.Top || r.right != screen.Right || r.bottom != screen.Bottom)
                    throw new Exception("Reveal does not cover " + screen.DeviceName);
            }
            CheckApps();
            ShowDesktop.Toggle();
            ShowDesktop.Peek(false);
            WaitFor(() => ShowDesktop.Shown && views.Exists(w => w.IsActive) &&
                views.TrueForAll(w => w.IsVisible && ((Border)w.Content).Opacity >= 0.99), "Desktop reveal did not stay visible");
            CheckApps();
            ShowDesktop.Toggle();
            ShowDesktop.Toggle();
            ShowDesktop.Toggle();
            WaitFor(() => !ShowDesktop.Shown && !views.Exists(w => w.IsVisible), "Reveal did not dismiss");
            CheckApps();
            ShowDesktop.Toggle();
            var other = new Window { Width = 100, Height = 100 };
            try
            {
                other.Show();
                other.Activate();
                WaitFor(() => !ShowDesktop.Shown && !views.Exists(w => w.IsVisible) && other.IsActive,
                    "Switching apps did not leave the desktop view");
            }
            finally { other.Close(); }
            Console.WriteLine($"PASS desktop reveal on {screens.Count} screens");

            WindowTheme.Install(CssTheme.Read(".task-preview-picture { width: 160px; height: 100px; }"));
            var preview = new TaskPreview(new TasksSettings(), "bottom", screens[0]);
            var tasks = new List<TaskWindow> { new() { Info = new WindowInfo { Handle = first, Title = "Test" } } };
            var button = new RECT { left = 20, right = 60, top = 500, bottom = 540 };
            try
            {
                preview.Display(tasks, button);
                var handle = Win32Window.Handle(preview);
                preview.Dismiss();
                if (Native.IsWindowVisible(handle)) throw new Exception("Preview stayed visible");
                preview.Display(tasks, button);
                if (Win32Window.Handle(preview) != handle || !Native.IsWindowVisible(handle))
                    throw new Exception("Preview was not reused");
                CheckApps();
            }
            finally
            {
                preview.Close();
                WindowTheme.Install(null);
            }
        }
        finally
        {
            ShowDesktop.Reset();
            DestroyWindow(first);
            DestroyWindow(second);
            DestroyWindow(minimized);
        }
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
