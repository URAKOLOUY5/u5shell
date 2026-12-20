using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace u5shell;

public static class StoreAppHost
{
    public static Action<string> Log;

    // Takes effect on the next host start. False leaves Win shortcuts free.
    public static bool WindowsKeys;

    const string HostName = "ShellAppRuntime";

    // DLLs that launch Start and Search
    static readonly string[] Libraries = { "twinui.pcshell.dll", "twinui.dll", "windows.immersiveshell.serviceprovider.dll" };

    // Match the start of each name
    static readonly string[] Unwanted =
    {
        "Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy!",
        "MicrosoftWindows.Client.CBS_cw5n1h2txyewy!CortanaUI", // SearchHost
        // Windows also preloads Search by its extension name
        "com.microsoft.windows.app.search",
        //The Windows notification view plays sounds too
        "Windows.Internal.ShellExperience.ToastCenter",
    };

    const int MaxRestarts = 3;

    static bool started;
    static volatile bool stopping;
    internal static volatile int HostPid;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb;
        public IntPtr reserved, desktop, title;
        public int x, y, cx, cy, charsX, charsY, fill, flags;
        public short show, cbReserved2;
        public IntPtr reserved2, stdIn, stdOut, stdErr;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION
    {
        public IntPtr process, thread;
        public int pid, tid;
    }

    // Both debug events start with a file handle. The DLL base address follows it.
    [StructLayout(LayoutKind.Explicit, Size = 176)]
    struct DEBUG_EVENT
    {
        [FieldOffset(0)] public uint code;
        [FieldOffset(4)] public int pid;
        [FieldOffset(8)] public int tid;
        [FieldOffset(16)] public IntPtr file;
        [FieldOffset(16)] public uint exception;
        [FieldOffset(24)] public IntPtr address;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public long perProcessUserTimeLimit, perJobUserTimeLimit;
        public uint limitFlags;
        public UIntPtr minimumWorkingSetSize, maximumWorkingSetSize;
        public uint activeProcessLimit;
        public UIntPtr affinity;
        public uint priorityClass, schedulingClass;
        public ulong readOperations, writeOperations, otherOperations, readTransfer, writeTransfer, otherTransfer;
        public UIntPtr processMemoryLimit, jobMemoryLimit, peakProcessMemoryUsed, peakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string app, StringBuilder command, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WaitForDebugEvent(out DEBUG_EVENT e, int ms);

    [DllImport("kernel32.dll")]
    static extern bool ContinueDebugEvent(int pid, int tid, uint status);

    [DllImport("kernel32.dll")]
    static extern bool DebugActiveProcessStop(int pid);

    [DllImport("kernel32.dll")]
    static extern bool DebugSetProcessKillOnExit(bool kill);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetFinalPathNameByHandleW(IntPtr file, StringBuilder path, int size, int flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool VirtualProtectEx(IntPtr process, IntPtr address, IntPtr size, uint protect, out uint old);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteProcessMemory(IntPtr process, IntPtr address, byte[] data, IntPtr size, out IntPtr written);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadProcessMemory(IntPtr process, IntPtr address, byte[] data, IntPtr size, out IntPtr read);

    [DllImport("kernel32.dll")]
    static extern bool FlushInstructionCache(IntPtr process, IntPtr address, IntPtr size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string name);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)]
    static extern IntPtr GetProcAddress(IntPtr module, string name);

    [DllImport("user32.dll")]
    static extern IntPtr GetShellWindow();

    [DllImport("user32.dll")]
    static extern bool IsHungAppWindow(IntPtr h);

    const uint DEBUG_ONLY_THIS_PROCESS = 0x2;
    const uint EXCEPTION_DEBUG_EVENT = 1;
    const uint CREATE_PROCESS_DEBUG_EVENT = 3;
    const uint EXIT_PROCESS_DEBUG_EVENT = 5;
    const uint LOAD_DLL_DEBUG_EVENT = 6;
    const uint EXCEPTION_BREAKPOINT = 0x80000003;
    const uint DBG_CONTINUE = 0x00010002;
    const uint DBG_EXCEPTION_NOT_HANDLED = 0x80010001;
    const uint PAGE_READWRITE = 0x4;
    const uint PAGE_EXECUTE_READWRITE = 0x40;

    // Shortcut registration ends up here
    const string KeysLibrary = "win32u.dll";
    const string KeysFunction = "NtUserRegisterHotKey";

    static void Write(string text)
    {
        if (Log != null) Log("store apps: " + text);
    }

    // The job closes with u5shell, even on a crash. Explorer needs the host gone to restore its taskbar.
    static IntPtr job;

    const uint JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK = 0x1000;
    const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x2000;
    const int JobObjectExtendedLimitInformation = 9;

    static void Bind(IntPtr process)
    {
        if (job == IntPtr.Zero)
        {
            var j = CreateJobObjectW(IntPtr.Zero, null);
            if (j == IntPtr.Zero)
            {
                Write("no job for the host, error " + Marshal.GetLastWin32Error());
                return;
            }
            var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            info.limitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE | JOB_OBJECT_LIMIT_SILENT_BREAKAWAY_OK;
            if (!SetInformationJobObject(j, JobObjectExtendedLimitInformation, ref info, Marshal.SizeOf(info)))
            {
                Write("host job not set, error " + Marshal.GetLastWin32Error());
                CloseHandle(j);
                return;
            }
            job = j;
        }
        if (!AssignProcessToJobObject(job, process)) Write("host not bound to u5shell, error " + Marshal.GetLastWin32Error());
    }

    public static bool Running
    {
        get { return Process.GetProcessesByName(HostName).Length > 0; }
    }

    public static void Start()
    {
        if (started) return;
        started = true;
        // Windows delivers debug events to the thread that started the host
        var worker = new Thread(Work);
        worker.IsBackground = true;
        worker.Name = "u5shell.StoreAppHost";
        worker.Start();
    }

    static void Work()
    {
        try
        {
            var trim = true;
            for (var i = 0; i <= MaxRestarts && !stopping; i++)
            {
                var begin = Environment.TickCount64;
                if (!Running)
                {
                    // Explorer can take a moment to release the shell
                    for (var j = 0; j < 50 && GetShellWindow() != IntPtr.Zero; j++) Thread.Sleep(100);
                    if (GetShellWindow() != IntPtr.Zero)
                    {
                        Write("another shell is running, no host started");
                        return;
                    }
                    var startup = i == 0 ? StartupApps.Prepare() : null;
                    try
                    {
                        if (!Launch(trim)) return;
                    }
                    finally
                    {
                        // We still have to run enabled startup entries if the host fails
                        if (startup is { Count: > 0 }) StartupApps.Schedule(startup);
                    }
                }
                // Reuse a running host. Closing it would also close its Store apps
                else
                {
                    Write("host already running");
                    foreach (var p in Process.GetProcessesByName(HostName))
                    {
                        try
                        {
                            Bind(p.Handle);
                        }
                        catch (Exception e)
                        {
                            Write("host not bound to u5shell: " + e.Message);
                        }
                    }
                }

                foreach (var p in Process.GetProcessesByName(HostName))
                {
                    HostPid = p.Id;
                    // Leftovers from the old shell can hang startup
                    if (!p.WaitForExit(10000) && IsHungAppWindow(GetShellWindow()))
                    {
                        Write("host hangs");
                        ExplorerShell.End(p.Id);
                    }
                    else p.WaitForExit();
                    HostPid = 0;
                }
                if (stopping) return;
                var early = Environment.TickCount64 - begin < 30000;
                // Explorer can win the race on restart. Otherwise a Windows update may have changed what the host needs.
                var explorer = ExplorerShell.WaitForTaskbar(5000);
                if (early && !explorer) trim = false;
                Write("host ended" + (explorer ? " beside explorer" : "") + ", starting it again" + (trim ? "" : " unchanged"));
                if (!stopping) ExplorerShell.SendAway();
            }
            if (!stopping) Write("host ended too often, not started again");
        }
        catch (Exception e)
        {
            Write("host failed: " + e.Message);
        }
        finally { HostPid = 0; }
    }

    // Windows restarts Explorer automatically here
    public static void Stop()
    {
        stopping = true;
        foreach (var p in Process.GetProcessesByName(HostName))
        {
            try
            {
                p.Kill();
                p.WaitForExit(2000);
            }
            catch (Exception e)
            {
                Write("host not ended: " + e.Message);
            }
        }
    }

    static bool Launch(bool trim)
    {
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var exe = Path.Combine(system, HostName + ".exe");
        if (!File.Exists(exe))
        {
            Write(exe + " is missing, store apps will not start");
            return false;
        }

        var names = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
        if (trim)
            foreach (var library in Libraries)
            {
                var path = Path.Combine(system, library);
                if (File.Exists(path)) names[library] = FindNames(path);
            }
        //Handled by FreeKeys
        if (trim && !WindowsKeys) names[KeysLibrary] = new List<long>();

        var si = new STARTUPINFO();
        si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
        PROCESS_INFORMATION pi;
        // Avoid the slower debug heap for the lifetime of the host
        Environment.SetEnvironmentVariable("_NO_DEBUG_HEAP", "1");
        try
        {
            if (!CreateProcessW(exe, null, IntPtr.Zero, IntPtr.Zero, false, DEBUG_ONLY_THIS_PROCESS, IntPtr.Zero, system, ref si, out pi)) throw new Win32Exception();
        }
        finally
        {
            Environment.SetEnvironmentVariable("_NO_DEBUG_HEAP", null);
        }
        DebugSetProcessKillOnExit(false);
        Bind(pi.process);

        try
        {
            var changed = Change(pi, names);
            Write("host started, " + changed + " names changed");
        }
        finally
        {
            DebugActiveProcessStop(pi.pid);
            CloseHandle(pi.thread);
            CloseHandle(pi.process);
        }
        return true;
    }

    static int Change(PROCESS_INFORMATION pi, Dictionary<string, List<long>> names)
    {
        var changed = 0;
        var time = Stopwatch.StartNew();
        while (names.Count > 0 && time.ElapsedMilliseconds < 10000)
        {
            DEBUG_EVENT e;
            if (!WaitForDebugEvent(out e, 500)) continue;
            var status = DBG_CONTINUE;
            if (e.code == EXCEPTION_DEBUG_EVENT && e.exception != EXCEPTION_BREAKPOINT) status = DBG_EXCEPTION_NOT_HANDLED;
            if (e.code == LOAD_DLL_DEBUG_EVENT && e.file != IntPtr.Zero)
            {
                var path = new StringBuilder(1024);
                GetFinalPathNameByHandleW(e.file, path, path.Capacity, 0);
                var library = Path.GetFileName(path.ToString());
                List<long> offsets;
                if (names.TryGetValue(library, out offsets))
                {
                    foreach (var offset in offsets)
                        if (Spoil(pi.process, e.address.ToInt64() + offset)) changed++;
                    if (library.Equals(KeysLibrary, StringComparison.OrdinalIgnoreCase))
                        Write(FreeKeys(pi.process, e.address.ToInt64()) ? "Windows key shortcuts left to other programs" : "Windows key shortcuts could not be freed");
                    names.Remove(library);
                }
            }
            if ((e.code == LOAD_DLL_DEBUG_EVENT || e.code == CREATE_PROCESS_DEBUG_EVENT) && e.file != IntPtr.Zero) CloseHandle(e.file);
            ContinueDebugEvent(e.pid, e.tid, status);
            if (e.code == EXIT_PROCESS_DEBUG_EVENT) break;
        }
        return changed;
    }

    //  Change the first letter to break the name match
    static bool Spoil(IntPtr process, long name)
    {
        var data = Encoding.Unicode.GetBytes("X");
        var address = new IntPtr(name);
        var size = new IntPtr(data.Length);
        uint old;
        if (!VirtualProtectEx(process, address, size, PAGE_READWRITE, out old)) return false;
        IntPtr written;
        var done = WriteProcessMemory(process, address, data, size, out written);
        VirtualProtectEx(process, address, size, old, out old);
        return done;
    }

    // Leave Win shortcuts free for other apps. Other shortcuts still work
    static bool FreeKeys(IntPtr process, long library)
    {
        var own = GetModuleHandleW(KeysLibrary);
        var function = own == IntPtr.Zero ? IntPtr.Zero : GetProcAddress(own, KeysFunction);
        if (function == IntPtr.Zero) return false;
        var address = new IntPtr(library + function.ToInt64() - own.ToInt64());

        var code = new byte[24];
        var size = new IntPtr(code.Length);
        IntPtr done;
        if (!ReadProcessMemory(process, address, code, size, out done)) return false;
        // Leave unfamiliar versions and existing patches alone
        byte[] known = { 0x4C, 0x8B, 0xD1, 0xB8, 0, 0, 0, 0, 0xF6, 0x04, 0x25, 0x08, 0x03, 0xFE, 0x7F, 0x01, 0x75, 0x03, 0x0F, 0x05, 0xC3, 0xCD, 0x2E, 0xC3 };
        for (var i = 0; i < known.Length; i++)
            if (code[i] != known[i] && (i < 4 || i > 7)) return false;

        byte[] changed =
        {
            0xB8, 0x01, 0x00, 0x00, 0x00,                   // mov eax, 1
            0x41, 0xF6, 0xC0, 0x08,                         // test r8b, MOD_WIN
            0x75, 0x0A,                                     // jne to ret
            0x4C, 0x8B, 0xD1,                               // mov r10, rcx
            0xB8, code[4], code[5], code[6], code[7],       // mov eax, number
            0x0F, 0x05,                                     //syscall
            0xC3,                                           //ret
            0xCC, 0xCC,
        };
        uint old;
        if (!VirtualProtectEx(process, address, size, PAGE_EXECUTE_READWRITE, out old)) return false;
        var written = WriteProcessMemory(process, address, changed, size, out done);
        VirtualProtectEx(process, address, size, old, out old);
        FlushInstructionCache(process, address, size);
        return written;
    }

    // Look up offsets on disk. They change between Windows builds
    static List<long> FindNames(string path)
    {
        var file = File.ReadAllBytes(path);
        var pe = BitConverter.ToInt32(file, 0x3C);
        int sections = BitConverter.ToUInt16(file, pe + 6);
        var table = pe + 24 + BitConverter.ToUInt16(file, pe + 20);

        var result = new List<long>();
        for (var i = 0; i < sections; i++)
        {
            var section = table + 40 * i;
            if (Encoding.ASCII.GetString(file, section, 8).TrimEnd('\0') != ".rdata") continue;
            long address = BitConverter.ToUInt32(file, section + 12);
            var data = new ReadOnlySpan<byte>(file, BitConverter.ToInt32(file, section + 20), BitConverter.ToInt32(file, section + 16));
            foreach (var name in Unwanted)
            {
                var text = Encoding.Unicode.GetBytes(name);
                var at = 0;
                int next;
                while ((next = data.Slice(at).IndexOf(text)) >= 0)
                {
                    result.Add(address + at + next);
                    at += next + text.Length;
                }
            }
        }
        return result;
    }
}