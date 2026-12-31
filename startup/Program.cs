using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace u5shell;

// Keep recovery independent of Avalonia and the bundled .NET runtime.
internal static class Program
{
    const string Winlogon = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";
    static readonly string Shell = Path.Combine(AppContext.BaseDirectory, "u5shell.exe");

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string name);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);

    [DllImport("user32.dll")]
    static extern IntPtr SendMessageTimeoutW(IntPtr window, uint msg, IntPtr w, IntPtr l,
        uint flags, uint timeout, out IntPtr result);

    static bool Responsive(int pid)
    {
        var window = IntPtr.Zero;
        while ((window = FindWindowExW(IntPtr.Zero, window, "Shell_TrayWnd", null)) != IntPtr.Zero)
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner == pid)
                return SendMessageTimeoutW(window, 0, IntPtr.Zero, IntPtr.Zero, 2, 500, out _) != IntPtr.Zero;
        }
        return false;
    }

    static bool OwnsSignIn(RegistryKey key) =>
        string.Equals((key?.GetValue("Shell") as string)?.Trim('"'), Application.ExecutablePath,
            StringComparison.OrdinalIgnoreCase);

    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--report" && Guid.TryParseExact(args[1], "N", out var report))
        {
            Show(report, false, "Unhandled exception", "");
            return;
        }
        if (args.Length != 0) return;
        using var guard = new Mutex(true, @"Local\u5shell.Startup", out var first);
        if (!first) return;
        using (var key = Registry.CurrentUser.OpenSubKey(Winlogon))
            if (!OwnsSignIn(key)) return;

        var id = Guid.NewGuid();
        var startup = true;
        string failure;
        try
        {
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, "u5shell." + id.ToString("N"));
            using var child = Process.Start(new ProcessStartInfo(Shell, "--session --watch " + id.ToString("N"))
                { UseShellExecute = false, WorkingDirectory = AppContext.BaseDirectory });
            var elapsed = Stopwatch.StartNew();
            while (!child.WaitForExit(200))
            {
                if (ready.WaitOne(0) && Responsive(child.Id))
                {
                    startup = false;
                    child.WaitForExit();
                    break;
                }
                if (elapsed.Elapsed.TotalSeconds < 60) continue;
                child.Kill();
                child.WaitForExit(5000);
                throw new TimeoutException("The taskbar did not respond within 60 seconds.");
            }
            if (!startup && child.ExitCode == 0) return;
            failure = $"Process exit code 0x{child.ExitCode:X8}";
        }
        catch (Exception ex) { failure = ex.ToString(); }

        // An update or uninstall can intentionally stop this instance.
        var status = "Windows Explorer was requested for this session and future sign-ins.";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Winlogon, true);
            if (!OwnsSignIn(key)) return;
            key.SetValue("Shell", "explorer.exe");
        }
        catch (Exception ex)
        {
            status = "Could not restore the sign-in setting. Check it before signing out.";
            failure += Environment.NewLine + ex;
        }
        try
        {
            using var explorer = Process.Start(new ProcessStartInfo(Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
                { UseShellExecute = false });
        }
        catch (Exception ex)
        {
            status = "Press Ctrl+Shift+Esc and run explorer.exe from Task Manager.";
            failure += Environment.NewLine + ex;
        }
        guard.ReleaseMutex();
        Show(id, startup, failure, status);
    }

    static void Show(Guid id, bool startup, string failure, string status)
    {
        var path = CrashReport.FileName(id);
        try
        {
            if (File.Exists(path))
            {
                failure = File.ReadAllText(path) + Environment.NewLine + failure;
                File.Delete(path);
            }
        }
        catch { }
        try
        {
            Application.EnableVisualStyles();
            using var dialog = new ErrorDialog(startup, status, failure);
            dialog.ShowDialog();
        }
        catch
        {
            MessageBox.Show(status + "\n\n" + failure, "u5shell", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }
}
