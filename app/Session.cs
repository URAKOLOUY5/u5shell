using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace u5shell;

public class SessionAction
{
    public string Name = "";
    public string Glyph = "";
    // Also shown in the Start sidebar
    public bool InSideBar;
    // Ask before closing apps
    public bool Confirm;
    public Action Run;
    // Allow forced close only for actions that ask first
    public Action Force;
}

public static class Session
{
    [DllImport("user32.dll")]
    static extern bool LockWorkStation();

    [DllImport("wtsapi32.dll")]
    static extern bool WTSDisconnectSession(IntPtr server, int session, bool wait);

    [DllImport("powrprof.dll")]
    static extern bool IsPwrHibernateAllowed();

    [DllImport("powrprof.dll")]
    static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

    public static readonly List<SessionAction> Actions = Build();

    static List<SessionAction> Build()
    {
        var list = new List<SessionAction>();
        list.Add(Make(Locale.Get("session.lock"), "", false, false, delegate { LockWorkStation(); }));
        // Lock without closing apps
        list.Add(Make(Locale.Get("session.switch-user"), "", true, false, delegate { WTSDisconnectSession(IntPtr.Zero, -1, false); }));
        list.Add(Make(Locale.Get("session.logout"), "", true, true, delegate { Shutdown("/l"); }, delegate { Shutdown("/l /f"); }));
        list.Add(Make(Locale.Get("session.sleep"), "", false, false, delegate { SetSuspendState(false, false, false); }));
        if (IsPwrHibernateAllowed()) list.Add(Make(Locale.Get("session.hibernate"), "", false, false, delegate { SetSuspendState(true, false, false); }));
        list.Add(Make(Locale.Get("session.restart"), "", true, true, delegate { Shutdown("/r /t 0"); }, delegate { Shutdown("/r /t 0 /f"); }));
        list.Add(Make(Locale.Get("session.shutdown"), "", true, true, delegate { Shutdown("/s /t 0"); }, delegate { Shutdown("/s /t 0 /f"); }));
        return list;
    }

    static SessionAction Make(string name, string glyph, bool side, bool confirm, Action run, Action force = null)
    {
        var a = new SessionAction();
        a.Name = name;
        a.Glyph = glyph;
        a.InSideBar = side;
        a.Confirm = confirm;
        a.Run = run;
        a.Force = force;
        return a;
    }

    // Closes running apps
    static SessionAction Ending(string name, string glyph, string args)
    {
        var a = Make(name, glyph, true, true, delegate { Shutdown(args); });
        a.Force = delegate { Shutdown(args + " /f"); };
        return a;
    }

    static void Shutdown(string args)
    {
        Launcher.Open(System.IO.Path.Combine(Environment.SystemDirectory, "shutdown.exe"), args, "", false);
    }
}