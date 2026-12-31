using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Avalonia;

namespace u5shell;

public static class Program
{
    static Guid reportId;
    static bool supervised;
    static int reporting;

    [STAThread]
    public static void Main(string[] args)
    {
        supervised = args.Length == 3 && args[0] == "--session" && args[1] == "--watch"
            && Guid.TryParseExact(args[2], "N", out reportId);
        if (!supervised) reportId = Guid.NewGuid();
        AppDomain.CurrentDomain.UnhandledException += OnCrash;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    internal static void Ready()
    {
        if (!supervised) return;
        using var ready = EventWaitHandle.OpenExisting("u5shell." + reportId.ToString("N"));
        ready.Set();
    }

    static void OnCrash(object sender, UnhandledExceptionEventArgs e)
    {
        if (Interlocked.Exchange(ref reporting, 1) != 0) return;
        try { File.WriteAllText(CrashReport.FileName(reportId), e.ExceptionObject.ToString()); }
        catch { }
        try { LogonSession.Log?.Invoke("CRASH " + e.ExceptionObject); }
        catch { }
        if (supervised) return;
        try
        {
            using var reporter = Process.Start(new ProcessStartInfo(
                Path.Combine(AppContext.BaseDirectory, "Startup.exe"), "--report " + reportId.ToString("N"))
                { UseShellExecute = false });
        }
        catch { }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>().UsePlatformDetect();
    }
}
