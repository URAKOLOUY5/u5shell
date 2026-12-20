using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Interactivity;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;

namespace u5shell;

public partial class App : Application
{
    CancellationTokenSource cts = new CancellationTokenSource();
    Mutex single;
    OverlayWindow overlay;
    ShellManager shell;
    string logPath;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Window.WindowOpenedEvent.AddClassHandler(typeof(Window), delegate(object sender, RoutedEventArgs e)
        {
            if (sender is not Window w) return;
            TextOptions.SetTextRenderingMode(w, TextRenderingMode.Antialias);
            Win32Window.MakeClickThrough(w);
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var desktop = ApplicationLifetime as IClassicDesktopStyleApplicationLifetime;
        if (desktop == null)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }
        desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        desktop.Exit += OnExit;
        var args = desktop.Args ?? new string[0];
        LogonSession.Read(args);
        bool created;
        single = new Mutex(true, "u5shell.SingleInstance", out created);
        if (!created && !(LogonSession.Restarted && WaitForCrashed()))
        {
            Environment.Exit(0);
            return;
        }

        logPath = ConfigFiles.State("u5shell.log");
        try
        {
            System.Diagnostics.Process.GetCurrentProcess().PriorityClass = System.Diagnostics.ProcessPriorityClass.AboveNormal;
        }
        catch (Exception ex)
        {
            Log("priority: " + ex.Message);
        }
        string prepared;
        try
        {
            prepared = ConfigFiles.Prepare();
        }
        catch (Exception ex)
        {
            prepared = " " + ex.Message;
        }
        LogonSession.Log = Log;
        Log("started" + (LogonSession.Active ? " as the shell of the session" : "") + (LogonSession.Restarted ? " after a crash" : ""));
        if (prepared.Length > 0) Log("config:" + prepared);
        overlay = new OverlayWindow();
        Activation.Log = Log;

        var svc = new ListenerService();
        svc.Status += Log;
        svc.Received += OnReceived;

        var pipe = new PipeService();
        pipe.Status += Log;
        pipe.Received += OnReceived;
        TrayHost.Instance.Balloon += OnReceived;
        DeviceHost.Notify += OnReceived;

        shell = new ShellManager(overlay);
        shell.Log = Log;
        shell.Start();
        LogonSession.Started();

        Task.Run(delegate { return svc.RunAsync(cts.Token); });
        Task.Run(delegate { return pipe.RunAsync(cts.Token); });
        base.OnFrameworkInitializationCompleted();
    }

    bool WaitForCrashed()
    {
        try
        {
            return single.WaitOne(15000);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    void Log(string s)
    {
        try
        {
            lock (cts) File.AppendAllText(logPath, DateTime.Now.ToString("HH:mm:ss.fff") + " " + s + "\n");
        }
        catch
        {
        }
    }

    void OnReceived(NotificationItem n)
    {
        Dispatcher.UIThread.Post(delegate
        {
            Log("toast app=" + n.App);
            overlay.Push(n);
        });
    }

    void OnExit(object sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        cts.Cancel();
        if (shell != null) shell.Close();
    }
}