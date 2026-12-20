using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

public static class ElevatedHelper
{
    public static Action<string> Log;

    [DllImport("user32.dll")]
    static extern bool IsWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern IntPtr SendMessageTimeoutW(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);

    static Window window;
    static Win32Properties.CustomWindowStylesCallback styles;
    static Win32Properties.CustomWndProcHookCallback hook;
    static DispatcherTimer watch;
    static uint hello;
    static uint key;
    static uint change;
    static uint wheel;
    static IntPtr helper = IntPtr.Zero;
    static int starts;
    static bool installing;
    static int ownLevel;

    static string DeclinedFile
    {
        get { return ConfigFiles.State("helper.declined"); }
    }

    public static bool Installed
    {
        get { return File.Exists(HelperProtocol.InstalledExe); }
    }

    static void Write(string s)
    {
        if (Log != null) Log("helper: " + s);
    }

    public static void Start()
    {
        ownLevel = Integrity.OfProcess((uint)Environment.ProcessId);
        if (ownLevel >= 0x3000) return;

        hello = Native.RegisterWindowMessage(HelperProtocol.HelloMessage);
        key = Native.RegisterWindowMessage(HelperProtocol.KeyMessage);
        change = Native.RegisterWindowMessage(HelperProtocol.WindowMessage);
        wheel = Native.RegisterWindowMessage(HelperProtocol.WheelMessage);

        window = new Window();
        styles = delegate(uint style, uint ex) { return new ValueTuple<uint, uint>(style, ex | (uint)Native.WS_EX_TOOLWINDOW | (uint)Native.WS_EX_NOACTIVATE); };
        Win32Window.AddStylesCallback(window, styles);
        hook = OnMessage;
        Win32Window.AddHook(window, hook);
        window.WindowDecorations = WindowDecorations.None;
        window.CanResize = false;
        window.ShowInTaskbar = false;
        window.ShowActivated = false;
        window.Background = Brushes.Transparent;
        window.TransparencyLevelHint = new WindowTransparencyLevel[] { WindowTransparencyLevel.Transparent };
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Position = new PixelPoint(-20000, -20000);
        window.Width = 0;
        window.Height = 0;
        window.Title = HelperProtocol.ClientTitle;

        watch = new DispatcherTimer();
        watch.Interval = TimeSpan.FromSeconds(3);
        watch.Tick += delegate { Watch(); };
        watch.Start();
        if (Installed) Watch();
        else if (!File.Exists(DeclinedFile)) Install();
    }

    public static void Stop()
    {
        if (window == null) return;
        watch.Stop();
        Win32Window.RemoveHook(window, hook);
        Win32Window.RemoveStylesCallback(window, styles);
        window.Close();
        window = null;
        helper = IntPtr.Zero;
    }

    static void Watch()
    {
        if (installing || !Installed) return;
        if (helper != IntPtr.Zero && IsWindow(helper)) return;
        helper = IntPtr.Zero;
        if (starts >= 5) return;
        starts++;
        if (starts == 5) Write("did not start, giving up");
        Task.Run(delegate { Run("schtasks.exe", "/run /tn \"" + HelperProtocol.TaskName + "\""); });
    }

    static void Run(string name, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, name), arguments);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            using (var p = Process.Start(psi))
            {
                p.WaitForExit();
                if (p.ExitCode != 0) Write(name + " failed, code " + p.ExitCode);
            }
        }
        catch (Exception e)
        {
            Write("start failed: " + e.Message);
        }
    }

    public static void Install()
    {
        var user = WindowsIdentity.GetCurrent().User.Value;
        Setup("install " + user, delegate(bool done, bool declined)
        {
            try
            {
                if (done) File.Delete(DeclinedFile);
                else if (declined) File.WriteAllText(DeclinedFile, "");
            }
            catch (Exception e)
            {
                Write(e.Message);
            }
            starts = 0;
            Watch();
        });
    }

    public static void Uninstall()
    {
        Setup("uninstall", delegate(bool done, bool declined)
        {
            if (done) File.WriteAllText(DeclinedFile, "");
        });
    }

    static void Setup(string arguments, Action<bool, bool> finished)
    {
        if (installing) return;
        installing = true;
        var dispatcher = Dispatcher.UIThread;
        Task.Run(delegate
        {
            var done = false;
            var declined = false;
            try
            {
                var psi = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, HelperProtocol.ProcessName + ".exe"), arguments);
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                using (var p = Process.Start(psi))
                {
                    p.WaitForExit();
                    done = p.ExitCode == 0;
                    Write(arguments.Split(' ')[0] + (done ? " done" : " failed, code " + p.ExitCode));
                }
            }
            catch (Win32Exception e)
            {
                declined = e.NativeErrorCode == 1223;
                Write(declined ? "permission not given" : "setup failed: " + e.Message);
            }
            catch (Exception e)
            {
                Write("setup failed: " + e.Message);
            }
            dispatcher.Post(delegate
            {
                installing = false;
                finished(done, declined);
            });
        });
    }

    static IntPtr OnMessage(IntPtr h, uint msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == hello)
        {
            handled = true;
            if (l.ToInt32() != HelperProtocol.Version)
            {
                Write("version " + l.ToInt32() + " is installed, needed is " + HelperProtocol.Version);
                if (!File.Exists(DeclinedFile)) Install();
                if (l.ToInt32() < HelperProtocol.OldestUsable || l.ToInt32() > HelperProtocol.Version) return IntPtr.Zero;
            }
            helper = w;
            starts = 0;
            Write("connected");
        }
        else if (msg == wheel)
        {
            handled = true;
            var value = w.ToInt64();
            var mods = 0;
            if ((value & HelperProtocol.KeyWin) != 0) mods |= Magnifier.Super;
            if ((value & HelperProtocol.KeyCtrl) != 0) mods |= Magnifier.Ctrl;
            if ((value & HelperProtocol.KeyAlt) != 0) mods |= Magnifier.Alt;
            if ((value & HelperProtocol.KeyShift) != 0) mods |= Magnifier.Shift;
            if (Magnifier.FromHelper((short)(value >> 16), mods, (int)l.ToInt64())) return new IntPtr(HelperProtocol.ReplySwallow);
        }
        else if (msg == key)
        {
            handled = true;
            var k = KeyPress.FromHelper(w, l);
            var swallow = false;
            if (!k.Handled)
            {
                swallow = WinKey.Handle(k);
                swallow |= Switcher.Instance.Handle(k);
            }
            var reply = 0;
            if (swallow) reply |= HelperProtocol.ReplySwallow;
            if (Switcher.Instance.Active) reply |= HelperProtocol.ReplyActive;
            if (k.WantsUnused) reply |= HelperProtocol.ReplyInject;
            return new IntPtr(reply);
        }
        return IntPtr.Zero;
    }

    static bool Ask(int what, IntPtr window)
    {
        if (helper == IntPtr.Zero) return false;
        IntPtr result;
        return SendMessageTimeoutW(helper, change, new IntPtr(what), window, 2, 500, out result) != IntPtr.Zero && result != IntPtr.Zero;
    }

    static bool OutOfReach(IntPtr window)
    {
        return helper != IntPtr.Zero && Integrity.OfWindow(window) > ownLevel;
    }

    public static bool Minimize(IntPtr window)
    {
        return OutOfReach(window) && Ask(HelperProtocol.DoMinimize, window);
    }

    public static bool Maximize(IntPtr window)
    {
        return OutOfReach(window) && Ask(HelperProtocol.DoMaximize, window);
    }

    public static bool Restore(IntPtr window)
    {
        return OutOfReach(window) && Ask(HelperProtocol.DoRestore, window);
    }

    public static bool Close(IntPtr window)
    {
        return OutOfReach(window) && Ask(HelperProtocol.DoClose, window);
    }

    public static void EnsureFocus(IntPtr window)
    {
        if (GetForegroundWindow() == window || Ask(HelperProtocol.DoFocus, window)) return;
        if (GetForegroundWindow() != window) Write("Windows refused the focus");
    }
}