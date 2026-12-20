using System;
using System.IO;
using System.Runtime.InteropServices;

namespace u5shell;

static class HelperProtocol
{
    // Bump this when messages change so u5shell reinstalls the helper
    public const int Version = 4;
    //Oldest supported helper version
    public const int OldestUsable = 4;
    public const string TaskName = "u5shell Helper";
    public const string ClientTitle = "u5shell.HelperClient";
    public const string ProcessName = "u5shell.Helper";

    // Helper to shell. wParam = helper HWND, lParam = Version
    public const string HelloMessage = "u5shell.Helper.Hello";
    // Helper to shell. wParam = key code and flags, lParam = timestamp. Returns Reply flags.
    public const string KeyMessage = "u5shell.Helper.Key";
    // Shell to helper. wParam = Do action, lParam = target HWND. Returns 1 on success.
    public const string WindowMessage = "u5shell.Helper.Window";
    // Helper to shell. wParam = flags and wheel delta (high word), lParam = timestamp. Returns Reply flags.
    public const string WheelMessage = "u5shell.Helper.Wheel";

    public const int KeyDown = 0x100;
    public const int KeyAlt = 0x200;
    public const int KeyShift = 0x400;
    //A mouse button, Shift, Ctrl or Alt is down
    public const int KeyOthers = 0x800;
    //Win is down
    public const int KeyWin = 0x1000;
    // WheelMessage only. Key messages use the key code
    public const int KeyCtrl = 0x2000;

    public const int ReplySwallow = 1;
    // Switcher is open
    public const int ReplyActive = 2;
    // Send the unused key
    public const int ReplyInject = 4;

    public const int DoFocus = 1;
    public const int DoMinimize = 2;
    public const int DoMaximize = 3;
    public const int DoRestore = 4;
    public const int DoClose = 5;

    public static string InstallFolder
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "u5shell"); }
    }

    public static string InstalledExe
    {
        get { return Path.Combine(InstallFolder, ProcessName + ".exe"); }
    }
}

static class Integrity
{
    [DllImport("kernel32.dll")]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    [DllImport("advapi32.dll")]
    static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

    [DllImport("advapi32.dll")]
    static extern bool GetTokenInformation(IntPtr token, int kind, IntPtr buffer, int size, out int needed);

    [DllImport("advapi32.dll")]
    static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);

    [DllImport("advapi32.dll")]
    static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    //  Treat inaccessible processes as elevated
    public const int Unknown = int.MaxValue;

    public static int OfProcess(uint pid)
    {
        var process = OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) return Unknown;
        var token = IntPtr.Zero;
        var buffer = Marshal.AllocHGlobal(256);
        try
        {
            int needed;
            if (!OpenProcessToken(process, 8, out token) || !GetTokenInformation(token, 25, buffer, 256, out needed)) return Unknown;
            var sid = Marshal.ReadIntPtr(buffer);
            int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            if (token != IntPtr.Zero) CloseHandle(token);
            CloseHandle(process);
        }
    }

    public static int OfWindow(IntPtr h)
    {
        uint pid;
        GetWindowThreadProcessId(h, out pid);
        return OfProcess(pid);
    }
}