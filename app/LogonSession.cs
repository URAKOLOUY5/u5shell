using System;
using System.Runtime.InteropServices;

namespace u5shell;

public static class LogonSession
{
    public static Action<string> Log;
    public static bool Active { get; private set; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr OpenEventW(uint access, bool inherit, string name);

    [DllImport("kernel32.dll")]
    static extern bool SetEvent(IntPtr h);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    const uint EVENT_MODIFY_STATE = 0x2;

    static void Write(string text)
    {
        if (Log != null) Log("session: " + text);
    }

    public static void Read(string[] args)
    {
        foreach (var a in args)
        {
            var s = a.ToLowerInvariant();
            if (s == "--session") Active = true;
        }
    }

    // Wait for the tray before telling apps the shell is ready
    public static void Started()
    {
        if (!Active) return;
        Signal();
    }

    //  Sign-in and some startup apps wait for these events
    static void Signal()
    {
        foreach (var name in new string[] { "Global\\msgina: ShellReadyEvent", "msgina: ShellReadyEvent", "ShellDesktopSwitchEvent", "Global\\ShellDesktopSwitchEvent" })
        {
            var h = OpenEventW(EVENT_MODIFY_STATE, false, name);
            if (h == IntPtr.Zero) continue;
            SetEvent(h);
            CloseHandle(h);
            Write("signaled " + name);
        }
    }
}
