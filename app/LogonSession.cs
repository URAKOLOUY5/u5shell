using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace u5shell;

public static class LogonSession
{
    public static Action<string> Log;
    public static bool Active { get; private set; }
    // The crashed instance may still hold the mutex
    public static bool Restarted { get; private set; }

    const string SessionKey = @"Software\u5shell\Session";
    const int CrashLimit = 3;
    static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(3);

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
            else if (s == "--restarted") Restarted = true;
        }
        if (Active) AppDomain.CurrentDomain.UnhandledException += OnCrash;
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

    // After repeated crashes use Explorer for this session. Try u5shell again at the next sign-in.
    static void OnCrash(object sender, UnhandledExceptionEventArgs e)
    {
        try
        {
            Write("CRASH " + e.ExceptionObject);
            if (CountCrash() >= CrashLimit)
            {
                Write("crashed " + CrashLimit + " times in " + CrashWindow.TotalMinutes + " minutes, explorer takes over");
                StoreAppHost.Stop();
                ExplorerShell.StartAsShell();
                return;
            }
            var psi = new ProcessStartInfo(Environment.ProcessPath, "--session --restarted");
            psi.UseShellExecute = false;
            using (Process.Start(psi)) { }
            Write("started again");
        }
        catch (Exception ex)
        {
            Write("after the crash: " + ex.Message);
        }
    }
    static int CountCrash()
    {
        using (var k = Registry.CurrentUser.CreateSubKey(SessionKey, true, RegistryOptions.Volatile))
        {
            var recent = new List<string>();
            foreach (var s in (k.GetValue("Crashes") as string ?? "").Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                long ticks;
                if (long.TryParse(s, out ticks) && DateTime.UtcNow - new DateTime(ticks) < CrashWindow) recent.Add(s);
            }
            recent.Add(DateTime.UtcNow.Ticks.ToString());
            k.SetValue("Crashes", string.Join(" ", recent));
            return recent.Count;
        }
    }
}