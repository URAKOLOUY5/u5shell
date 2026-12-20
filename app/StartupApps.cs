using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Tasks;
using Avalonia.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace u5shell;

internal sealed class StartupApps
{
    const string Version = @"Software\Microsoft\Windows\CurrentVersion\";
    const string Approved = Version + @"Explorer\StartupApproved\";
    const string Policy = Version + @"Policies\Explorer";
    const string RunMarker = "RunStuffHasBeenRun";
    const string FolderMarker = "StartupHasBeenRun";
    readonly List<ProcessStartInfo> runs = new();
    readonly List<ProcessStartInfo> folders = new();
    int skipped;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    static extern int RegCreateKeyExW(SafeRegistryHandle parent, string name, int reserved, IntPtr cls,
        int options, int access, IntPtr security, out SafeRegistryHandle key, out int disposition);

    [DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);

    // Claim these lists for this session only. Leave Run and StartupApproved alone.
    static bool Claim(RegistryKey session, string name)
    {
        const int REG_OPTION_VOLATILE = 1, KEY_READ = 0x20019, REG_CREATED_NEW_KEY = 1;
        var error = RegCreateKeyExW(session.Handle, name, 0, IntPtr.Zero, REG_OPTION_VOLATILE, KEY_READ,
            IntPtr.Zero, out var key, out var disposition);
        key?.Dispose();
        if (error != 0)
        {
            LogonSession.Log?.Invoke($"startup: cannot claim {name}, error {error}");
            return false;
        }
        return disposition == REG_CREATED_NEW_KEY;
    }

    internal void Add(string command, object approval, bool shortcut)
    {
        if (approval is byte[] { Length: > 0 } data && data[0] is 3 or 7)
        {
            skipped++;
            return;
        }
        if (shortcut)
            folders.Add(new ProcessStartInfo(command) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(command) });
        else if (Command(command) is { } start)
            runs.Add(start);
    }

    static ProcessStartInfo Command(string command)
    {
        command = command.Trim();
        if (command.Length == 0) return null;
        var quoted = command[0] == '"';
        var end = quoted ? command.IndexOf('"', 1) : command.IndexOfAny([' ', '\t']);
        if (quoted && end < 2) return null;
        if (end < 0) end = command.Length;
        // Some installers skip quotes even for paths under Program Files
        if (!quoted && Path.IsPathFullyQualified(command))
        {
            var exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            if (exe >= end && (exe + 4 == command.Length || char.IsWhiteSpace(command[exe + 4])))
                end = exe + 4;
        }
        var file = quoted ? command[1..end] : command[..end];
        var args = command[(quoted ? end + 1 : end)..].TrimStart();
        return new ProcessStartInfo(file, args) { UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory };
    }

    static bool PolicyDisabled(string name)
    {
        using var machine = Registry.LocalMachine.OpenSubKey(Policy);
        using var user = Registry.CurrentUser.OpenSubKey(Policy);
        return (machine?.GetValue(name) ?? user?.GetValue(name)) is 1;
    }

    void ReadRun(RegistryKey root, string path, string group)
    {
        using var run = root.OpenSubKey(path);
        if (run == null) return;
        using var approved = root.OpenSubKey(Approved + group);
        foreach (var name in run.GetValueNames())
            if (run.GetValue(name) is string text) Add(text, approved?.GetValue(name), false);
    }

    void ReadFolder(RegistryKey root, Environment.SpecialFolder folder)
    {
        var path = Environment.GetFolderPath(folder);
        if (!Directory.Exists(path)) return;
        using var approved = root.OpenSubKey(Approved + "StartupFolder");
        foreach (var file in new DirectoryInfo(path).GetFiles())
        {
            if (file.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase) ||
                (file.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
            Add(file.FullName, approved?.GetValue(file.Name), true);
        }
    }

    internal void Read(bool run, bool folder)
    {
        if (run)
        {
            if (!PolicyDisabled("DisableLocalMachineRun"))
            {
                ReadRun(Registry.LocalMachine, Version + "Run", "Run");
                ReadRun(Registry.LocalMachine, @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", "Run32");
            }
            if (!PolicyDisabled("DisableCurrentUserRun"))
                ReadRun(Registry.CurrentUser, Version + "Run", "Run");
        }
        if (folder)
        {
            ReadFolder(Registry.LocalMachine, Environment.SpecialFolder.CommonStartup);
            ReadFolder(Registry.CurrentUser, Environment.SpecialFolder.Startup);
        }
    }

    internal List<ProcessStartInfo> Select(Func<string, bool> claim)
    {
        if (skipped == 0) return null;
        var selected = new List<ProcessStartInfo>();
        if (claim(RunMarker)) selected.AddRange(runs);
        if (claim(FolderMarker)) selected.AddRange(folders);
        return selected;
    }

    public static List<ProcessStartInfo> Prepare()
    {
        if (!LogonSession.Active || GetSystemMetrics(67) != 0) return null; // SM_CLEANBOOT
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator)) return null;
            using var process = Process.GetCurrentProcess();
            using var session = Registry.CurrentUser.OpenSubKey(Version + @"Explorer\SessionInfo\" + process.SessionId, true);
            if (session == null) return null;

            using var ran = session.OpenSubKey(RunMarker);
            using var opened = session.OpenSubKey(FolderMarker);
            var apps = new StartupApps();
            apps.Read(ran == null, opened == null);
            var selected = apps.Select(name => Claim(session, name));
            if (selected != null) LogonSession.Log?.Invoke($"startup: {apps.skipped} disabled, {selected.Count} to start");
            return selected;
        }
        catch (Exception e)
        {
            LogonSession.Log?.Invoke("startup: " + e.Message);
            return null;
        }
    }

    public static void Schedule(List<ProcessStartInfo> apps)
    {
        //Wait for the tray before starting apps with tray icons
        Dispatcher.UIThread.Post(() => Task.Run(() => Start(apps)));
    }

    static void Start(List<ProcessStartInfo> apps)
    {
        foreach (var app in apps)
        {
            try { Process.Start(app)?.Dispose(); }
            catch (Exception e) { LogonSession.Log?.Invoke("startup: " + e.Message); }
        }
    }
}
