using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace u5shell;

public static class ExplorerShell
{
    public static Action<string> Log;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string cls, string name);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);

    [DllImport("user32.dll")]
    static extern bool PostMessageW(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll")]
    static extern bool TerminateProcess(IntPtr process, uint code);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationProcess(IntPtr process, int what, IntPtr buffer, int length, out int size);

    const uint PROCESS_TERMINATE = 0x1;
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    const int ProcessCommandLineInformation = 60;

    static void Write(string text)
    {
        if (Log != null) Log("explorer: " + text);
    }

    static IntPtr WindowOfExplorer(string cls, out int pid)
    {
        pid = 0;
        var h = IntPtr.Zero;
        while ((h = FindWindowExW(IntPtr.Zero, h, cls, null)) != IntPtr.Zero)
        {
            GetWindowThreadProcessId(h, out pid);
            if (NameOf(pid) == "explorer") return h;
        }
        pid = 0;
        return IntPtr.Zero;
    }

    static string NameOf(int pid)
    {
        try
        {
            using (var p = Process.GetProcessById(pid)) return p.ProcessName.ToLowerInvariant();
        }
        catch (Exception)
        {
            return "";
        }
    }

    //Skip u5shell's own Shell_TrayWnd
    public static bool HasTaskbar()
    {
        int pid;
        return WindowOfExplorer("Shell_TrayWnd", out pid) != IntPtr.Zero;
    }

    public static bool WaitForTaskbar(int ms)
    {
        var time = Stopwatch.StartNew();
        while (!HasTaskbar())
        {
            if (time.ElapsedMilliseconds > ms) return false;
            Thread.Sleep(100);
        }
        return true;
    }

    //  Ask Explorer to exit. If it keeps Store app frames alive, the next shell can hang.
    public static void SendAway()
    {
        for (var i = 0; i < 4; i++)
        {
            int pid;
            var taskbar = WindowOfExplorer("Shell_TrayWnd", out pid);
            if (taskbar == IntPtr.Zero) pid = Leftover();
            if (pid == 0) return;

            if (taskbar != IntPtr.Zero)
            {
                PostMessageW(taskbar, 0x5B4, IntPtr.Zero, IntPtr.Zero);
                if (WaitForExit(pid, 4000))
                {
                    Write(pid + " left");
                    EndLeftParts();
                    return;
                }
            }
            End(pid);
            //  Windows may restart Explorer once before it exits cleanly
            WaitForTaskbar(4000);
        }
        Write("keeps coming back");
    }

    // A leftover Search window can steal focus and clicks. Check again for late Explorer launches.
    static readonly string[] LeftParts = { "SearchHost", "StartMenuExperienceHost" };

    static void EndLeftParts()
    {
        Sweep();
        System.Threading.Tasks.Task.Delay(5000).ContinueWith(delegate { Sweep(); });
    }

    static void Sweep()
    {
        foreach (var name in LeftParts)
        foreach (var p in Process.GetProcessesByName(name))
        {
            try
            {
                p.Kill();
                Write(name + " " + p.Id + " left over by explorer, ended");
            }
            catch (Exception e)
            {
                Write(name + " " + p.Id + " not ended: " + e.Message);
            }
        }
    }

    //Explorer starts without arguments as the shell. Folder windows usually have a path or /factory.
    static int Leftover()
    {
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            var line = CommandLine(p.Id).Trim();
            if (line.EndsWith("explorer.exe", StringComparison.OrdinalIgnoreCase) || line.EndsWith("explorer.exe\"", StringComparison.OrdinalIgnoreCase)) return p.Id;
        }
        return 0;
    }

    static string CommandLine(int pid)
    {
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return "";
        var buffer = Marshal.AllocHGlobal(65536 + 16);
        try
        {
            // The text follows UNICODE_STRING in the same buffer
            int size;
            if (NtQueryInformationProcess(process, ProcessCommandLineInformation, buffer, 65536 + 16, out size) != 0) return "";
            return Marshal.PtrToStringUni(Marshal.ReadIntPtr(buffer, 8), (ushort)Marshal.ReadInt16(buffer) / 2);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseHandle(process);
        }
    }

    static bool WaitForExit(int pid, int ms)
    {
        try
        {
            using (var p = Process.GetProcessById(pid)) return p.WaitForExit(ms);
        }
        catch (ArgumentException)
        {
            // Already exited
            return true;
        }
    }

    const string WinlogonKey = @"Software\Microsoft\Windows NT\CurrentVersion\Winlogon";

    //Temporarily clear the shell override so Explorer starts the desktop. Restore it once the taskbar appears.
    public static void StartAsShell()
    {
        var explorer = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        object shell = null;
        var kind = Microsoft.Win32.RegistryValueKind.String;
        try
        {
            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(WinlogonKey, true))
            {
                shell = k == null ? null : k.GetValue("Shell", null, Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (shell != null)
                {
                    kind = k.GetValueKind("Shell");
                    k.DeleteValue("Shell", false);
                }
            }
        }
        catch (Exception e)
        {
            Write("Shell value not taken away: " + e.Message);
        }
        try
        {
            Process.Start(new ProcessStartInfo(explorer) { UseShellExecute = true }).Dispose();
            if (shell != null && !WaitForTaskbar(15000)) Write("no taskbar after 15s");
        }
        finally
        {
            if (shell != null)
            {
                try
                {
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(WinlogonKey, true))
                        k.SetValue("Shell", shell, kind);
                }
                catch (Exception e)
                {
                    // Explorer will handle the next sign-in
                    Write("Shell value not put back: " + e.Message);
                }
            }
        }
        Write("started as the shell");
    }

    // Use Task Manager's exit code so Windows doesn't restart Explorer after a suspected crash
    public static void End(int pid)
    {
        var process = OpenProcess(PROCESS_TERMINATE, false, pid);
        if (process == IntPtr.Zero) return;
        TerminateProcess(process, 1);
        CloseHandle(process);
        WaitForExit(pid, 2000);
        Write(pid + " did not end by itself, ended");
    }
}