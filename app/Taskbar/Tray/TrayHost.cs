using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace u5shell;

public class TaskOverlay
{
    public IImage Icon;
    // Restored from disk and still waiting for an update
    public bool Restored;
    // Track the owner even when its window is hidden in the tray
    public string Path = "";
}

public class TrayIcon
{
    public IntPtr Window;
    public uint Id;
    public uint CallbackMessage;
    public uint Version;
    public string Tip = "";
    public bool Hidden;
    public string Process = "";
    public uint ProcessId;
    public IImage Image;
}

public class TrayHost
{
    public static TrayHost Instance = new TrayHost();

    const int WM_COPYDATA = 0x4A;
    const uint TRAY_SIGNATURE = 0x34753423;
    const uint NIM_ADD = 0;
    const uint NIM_MODIFY = 1;
    const uint NIM_DELETE = 2;
    const uint NIM_SETFOCUS = 3;
    const uint NIM_SETVERSION = 4;
    const uint NIF_MESSAGE = 1;
    const uint NIF_ICON = 2;
    const uint NIF_TIP = 4;
    const uint NIF_STATE = 8;
    const uint NIF_INFO = 0x10;
    const uint NIS_HIDDEN = 1;
    const uint NIIF_ICON_MASK = 0xF;
    const uint NIIF_USER = 4;
    const uint NIN_BALLOONSHOW = 0x402;
    const uint NIN_BALLOONUSERCLICK = 0x405;

    const int OFF_MESSAGE = 4;
    const int OFF_WINDOW = 12;
    const int OFF_ID = 16;
    const int OFF_FLAGS = 20;
    const int OFF_CALLBACK = 24;
    const int OFF_ICON = 28;
    const int OFF_TIP = 32;
    const int OFF_STATE = 288;
    const int OFF_STATEMASK = 292;
    const int OFF_INFO = 296;
    const int OFF_VERSION = 808;
    const int OFF_INFOTITLE = 812;
    const int OFF_INFOFLAGS = 940;
    const int OFF_BALLOONICON = 960;
    const int MIN_SIZE = 812;

    public Action<string> Log;
    public event Action Changed;
    public event Action<NotificationItem> Balloon;
    public bool Active;
    public bool Takeover;
    public event Action ShellChanged;
    bool explorerRunning = true;
    bool pendingBroadcast;
    public List<TrayIcon> Icons = new List<TrayIcon>();

    WndProcDelegate proc;
    IntPtr hwnd = IntPtr.Zero;
    IntPtr notifyWnd = IntPtr.Zero;
    IntPtr bandWnd = IntPtr.Zero;
    HashSet<string> probed = new HashSet<string>();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool SetPropW(IntPtr h, string name, IntPtr value);
    DispatcherTimer timer;
    uint taskbarCreated;

    delegate IntPtr WndProcDelegate(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASS
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string lpszMenuName;
        public string lpszClassName;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct COPYDATASTRUCT
    {
        public IntPtr dwData;
        public int cbData;
        public IntPtr lpData;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern ushort RegisterClassW(ref WNDCLASS c);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool UnregisterClassW(string name, IntPtr instance);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowExW(int exStyle, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

    [DllImport("user32.dll")]
    static extern bool DestroyWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern IntPtr DefWindowProcW(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindWindowW(string cls, string name);

    [DllImport("user32.dll")]
    static extern bool IsWindow(IntPtr h);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern uint RegisterWindowMessageW(string s);

    [DllImport("user32.dll")]
    static extern bool PostMessageW(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(uint pid);

    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int h2, uint flags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string name);

    static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
    static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    static readonly IntPtr HWND_NOTOPMOST = new IntPtr(-2);

    public void Start()
    {
        if (timer != null) return;
        taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        explorerRunning = Process.GetProcessesByName("explorer").Length > 0;
        timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromSeconds(2);
        timer.Tick += delegate { Tick(); };
        timer.Start();
        Tick();
    }

    public bool OwnsShell()
    {
        return Active && Process.GetProcessesByName("explorer").Length == 0;
    }

    public bool ExplorerRunning
    {
        get { return explorerRunning; }
    }

    public bool WithExplorerTray(Action action)
    {
        if (hwnd != IntPtr.Zero) SetWindowPos(hwnd, HWND_NOTOPMOST, 0, 0, 0, 0, 0x13);
        var first = FindWindowW("Shell_TrayWnd", null);
        var found = first != IntPtr.Zero && first != hwnd;
        try
        {
            if (found) action();
        }
        finally
        {
            if (hwnd != IntPtr.Zero) SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, 0x13);
        }
        return found;
    }

    public void NotifyShellChanged()
    {
        RaiseShellChanged();
    }

    void RaiseShellChanged()
    {
        if (ShellChanged != null) ShellChanged();
    }

    public void Stop()
    {
        if (timer != null) timer.Stop();
        timer = null;
        TrayMenus.Stop();
        Release();
    }

    void Release()
    {
        if (hwnd != IntPtr.Zero)
        {
            DestroyWindow(hwnd);
            hwnd = IntPtr.Zero;
            bandWnd = IntPtr.Zero;
            UnregisterClassW("Shell_TrayWnd", GetModuleHandleW(null));
            PostMessageW(HWND_BROADCAST, taskbarCreated, IntPtr.Zero, IntPtr.Zero);
            Icons.Clear();
            Raise();
            if (Log != null) Log("tray: Shell_TrayWnd released");
            Active = false;
            RaiseShellChanged();
        }
        Active = false;
    }

    void Tick()
    {
        var running = Process.GetProcessesByName("explorer").Length > 0;
        if (running != explorerRunning)
        {
            explorerRunning = running;
            if (Log != null) Log("tray: explorer " + (running ? "started" : "stopped"));
            if (running) pendingBroadcast = true;
            RaiseShellChanged();
        }

        var first = FindWindowW("Shell_TrayWnd", null);
        if (hwnd == IntPtr.Zero)
        {
            if (first == IntPtr.Zero || Takeover) Claim();
            return;
        }

        if (!Takeover && first != hwnd)
        {
            Release();
            return;
        }

        if (first != hwnd && pendingBroadcast)
        {
            SetWindowPos(hwnd, HWND_TOPMOST, 0, 0, 0, 0, 0x13);
            pendingBroadcast = false;
            PostMessageW(HWND_BROADCAST, taskbarCreated, IntPtr.Zero, IntPtr.Zero);
            if (Log != null) Log("tray: raised above explorer's Shell_TrayWnd, re-announced");
        }
        Sweep();
    }

    void Claim()
    {
        proc = new WndProcDelegate(WndProc);
        var instance = GetModuleHandleW(null);

        var c = new WNDCLASS();
        c.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc);
        c.hInstance = instance;
        c.lpszClassName = "Shell_TrayWnd";
        if (RegisterClassW(ref c) == 0)
        {
            if (Log != null) Log("tray: RegisterClass failed " + Marshal.GetLastWin32Error());
            return;
        }

        hwnd = CreateWindowExW(0x88, "Shell_TrayWnd", "", 0x80000000, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
        {
            if (Log != null) Log("tray: CreateWindow failed " + Marshal.GetLastWin32Error());
            return;
        }

        var n = new WNDCLASS();
        n.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc);
        n.hInstance = instance;
        n.lpszClassName = "TrayNotifyWnd";
        RegisterClassW(ref n);
        notifyWnd = CreateWindowExW(0, "TrayNotifyWnd", "", 0x40000000, 0, 0, 0, 0, hwnd, IntPtr.Zero, instance, IntPtr.Zero);

        // ITaskbarList finds the taskband through this Shell_TrayWnd property
        var t = new WNDCLASS();
        t.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc);
        t.hInstance = instance;
        t.lpszClassName = "MSTaskSwWClass";
        RegisterClassW(ref t);
        bandWnd = CreateWindowExW(0, "MSTaskSwWClass", "Running applications", 0x40000000, 0, 0, 0, 0, hwnd, IntPtr.Zero, instance, IntPtr.Zero);
        SetPropW(hwnd, "TaskbandHWND", bandWnd);

        Active = true;
        RaiseShellChanged();
        if (Log != null) Log("tray: Shell_TrayWnd claimed");
        PostMessageW(HWND_BROADCAST, taskbarCreated, IntPtr.Zero, IntPtr.Zero);
        RestoreOverlays();
        AskForOverlays();
        // Some apps need another try during startup
        var again = new DispatcherTimer();
        again.Interval = TimeSpan.FromSeconds(3);
        again.Tick += delegate
        {
            again.Stop();
            AskForOverlays();
        };
        again.Start();
    }

    delegate bool EnumWindowsProc(IntPtr h, IntPtr l);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumWindowsProc p, IntPtr l);

    // Tell each window its taskbar button is ready so it can resend its overlay
    void AskForOverlays()
    {
        var created = RegisterWindowMessageW("TaskbarButtonCreated");
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            PostMessageW(h, created, IntPtr.Zero, IntPtr.Zero);
            return true;
        }, IntPtr.Zero);
    }

    // Copy the icon before SetOverlayIcon returns. A null handle clears it.
    const uint MSG_OVERLAY_ICON = 0x44F;

    public Dictionary<IntPtr, TaskOverlay> Overlays = new Dictionary<IntPtr, TaskOverlay>();
    public event Action OverlaysChanged;

    IntPtr OnOverlay(IntPtr wParam, IntPtr lParam)
    {
        TaskOverlay o;
        if (!Overlays.TryGetValue(wParam, out o))
        {
            o = new TaskOverlay();
            uint pid;
            GetWindowThreadProcessId(wParam, out pid);
            o.Path = ProgramPath(pid);
        }
        o.Icon = ConvertIcon(lParam);
        o.Restored = false;
        if (Log != null) Log("tray: overlay " + System.IO.Path.GetFileName(o.Path) + " icon=" + (o.Icon != null));
        // Drop the stale copy from disk
        foreach (var w in new List<IntPtr>(Overlays.Keys))
            if (w != wParam && Overlays[w].Restored && Overlays[w].Path.Equals(o.Path, StringComparison.OrdinalIgnoreCase)) Overlays.Remove(w);
        if (o.Icon == null) Overlays.Remove(wParam);
        else Overlays[wParam] = o;
        if (o.Icon == null) ForgetOverlay(o.Path);
        else RememberOverlay(o);
        if (OverlaysChanged != null) OverlaysChanged();
        return IntPtr.Zero;
    }

    // Some apps send badges only when they change. Save one per app across shell restarts.
    static string OverlayFolder
    {
        get { return ConfigFiles.State("overlays"); }
    }

    static string OverlayFile(string program)
    {
        using (var sha = System.Security.Cryptography.SHA1.Create())
            return System.IO.Path.Combine(OverlayFolder, BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(program.ToLowerInvariant()))).Replace("-", ""));
    }

    void RememberOverlay(TaskOverlay o)
    {
        if (o.Path.Length == 0) return;
        try
        {
            System.IO.Directory.CreateDirectory(OverlayFolder);
            var bitmap = o.Icon as Bitmap;
            if (bitmap == null) return;
            var file = OverlayFile(o.Path);
            using (var s = System.IO.File.Create(file + ".png")) bitmap.Save(s, PngBitmapEncoderOptions.Default);
            System.IO.File.WriteAllText(file + ".txt", o.Path, Encoding.UTF8);
        }
        catch (Exception e)
        {
            if (Log != null) Log("overlay not kept: " + e.Message);
        }
    }

    void ForgetOverlay(string program)
    {
        if (program.Length == 0) return;
        try
        {
            var file = OverlayFile(program);
            System.IO.File.Delete(file + ".png");
            System.IO.File.Delete(file + ".txt");
        }
        catch (Exception)
        {
        }
    }

    // Restore badges for apps still running
    void RestoreOverlays()
    {
        if (!System.IO.Directory.Exists(OverlayFolder)) return;
        var kept = new Dictionary<string, IImage>(StringComparer.OrdinalIgnoreCase);
        foreach (var txt in System.IO.Directory.GetFiles(OverlayFolder, "*.txt"))
        {
            try
            {
                var program = System.IO.File.ReadAllText(txt, Encoding.UTF8);
                var png = txt.Substring(0, txt.Length - 4) + ".png";
                if (!System.IO.File.Exists(png)) continue;
                Bitmap frame;
                using (var s = System.IO.File.OpenRead(png))
                    frame = new Bitmap(s);
                kept[program] = frame;
            }
            catch (Exception)
            {
            }
        }
        if (kept.Count == 0) return;

        var programs = new Dictionary<uint, string>();
        var restored = 0;
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            uint pid;
            GetWindowThreadProcessId(h, out pid);
            string path;
            if (!programs.TryGetValue(pid, out path))
            {
                path = ProgramPath(pid);
                programs[pid] = path;
            }
            IImage icon;
            if (path.Length > 0 && kept.TryGetValue(path, out icon) && !Overlays.ContainsKey(h))
            {
                var o = new TaskOverlay();
                o.Icon = icon;
                o.Path = path;
                o.Restored = true;
                Overlays[h] = o;
                restored++;
            }
            return true;
        }, IntPtr.Zero);

        // Clear the badge when the app exits
        foreach (var program in kept.Keys)
        {
            var running = false;
            foreach (var p in programs.Values)
                if (p.Equals(program, StringComparison.OrdinalIgnoreCase)) running = true;
            if (!running) ForgetOverlay(program);
        }
        if (Log != null) Log("tray: " + restored + " overlay windows restored");
        if (restored > 0 && OverlaysChanged != null) OverlaysChanged();
    }

    // Some apps stop sending alerts on a zero reply. Report busy only for fullscreen so we can save muted alerts.
    const uint MSG_NOTIFICATION_STATE = 0x4EF;
    const int QUNS_BUSY = 2;
    const int QUNS_ACCEPTS_NOTIFICATIONS = 5;

    IntPtr WndProc(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (h == bandWnd && h != IntPtr.Zero)
        {
            if (msg == MSG_OVERLAY_ICON) return OnOverlay(wParam, lParam);
        }
        if (msg == MSG_NOTIFICATION_STATE && h == hwnd) return new IntPtr(Fullscreen.Active ? QUNS_BUSY : QUNS_ACCEPTS_NOTIFICATIONS);
        if (msg == WM_COPYDATA && h == hwnd)
        {
            try
            {
                return OnCopyData(lParam);
            }
            catch (Exception e)
            {
                if (Log != null) Log("tray ERR " + e.Message);
                return IntPtr.Zero;
            }
        }
        return DefWindowProcW(h, msg, wParam, lParam);
    }

    IntPtr OnCopyData(IntPtr lParam)
    {
        var cds = (COPYDATASTRUCT)Marshal.PtrToStructure(lParam, typeof(COPYDATASTRUCT));
        var kind = cds.dwData.ToInt64();
        if (kind != 1) return IntPtr.Zero;
        if (cds.cbData < MIN_SIZE || cds.lpData == IntPtr.Zero) return IntPtr.Zero;

        var data = new byte[cds.cbData];
        Marshal.Copy(cds.lpData, data, 0, cds.cbData);
        if (BitConverter.ToUInt32(data, 0) != TRAY_SIGNATURE) return IntPtr.Zero;

        var message = BitConverter.ToUInt32(data, OFF_MESSAGE);
        var window = new IntPtr(BitConverter.ToInt32(data, OFF_WINDOW));
        var id = BitConverter.ToUInt32(data, OFF_ID);
        var flags = BitConverter.ToUInt32(data, OFF_FLAGS);

        var icon = Find(window, id);
        if (message == NIM_DELETE)
        {
            if (icon != null)
            {
                Icons.Remove(icon);
                Raise();
            }
            return new IntPtr(1);
        }

        if (message == NIM_ADD || message == NIM_MODIFY)
        {
            if (icon == null)
            {
                icon = new TrayIcon();
                icon.Window = window;
                icon.Id = id;
                GetWindowThreadProcessId(window, out icon.ProcessId);
                icon.Process = ProcessName(icon.ProcessId);
                Icons.Add(icon);
            }

            if ((flags & NIF_MESSAGE) != 0) icon.CallbackMessage = BitConverter.ToUInt32(data, OFF_CALLBACK);
            if ((flags & NIF_TIP) != 0) icon.Tip = ReadString(data, OFF_TIP, 128);
            if ((flags & NIF_STATE) != 0)
            {
                var state = BitConverter.ToUInt32(data, OFF_STATE);
                var mask = BitConverter.ToUInt32(data, OFF_STATEMASK);
                if ((mask & NIS_HIDDEN) != 0) icon.Hidden = (state & NIS_HIDDEN) != 0;
            }
            if ((flags & NIF_ICON) != 0) icon.Image = ConvertIcon(new IntPtr(BitConverter.ToInt32(data, OFF_ICON)));
            if ((flags & NIF_INFO) != 0) ShowBalloon(icon, data);
            Raise();
            return new IntPtr(1);
        }

        if (message == NIM_SETVERSION)
        {
            if (icon != null) icon.Version = BitConverter.ToUInt32(data, OFF_VERSION);
            return new IntPtr(1);
        }

        return new IntPtr(1);
    }

    // Without Explorer we have to turn balloons into toasts ourselves
    void ShowBalloon(TrayIcon icon, byte[] data)
    {
        if (Balloon == null || data.Length < OFF_INFOFLAGS + 4) return;
        var body = ReadString(data, OFF_INFO, 256);
        // Empty text cancels the balloon
        if (body.Length == 0) return;

        var title = ReadString(data, OFF_INFOTITLE, 64);
        var app = AppName(icon);
        if (title.Length == 0) title = app;

        var item = new NotificationItem(0, app, title, body, DateTime.Now);
        item.Icon = icon.Image;
        var kind = BitConverter.ToUInt32(data, OFF_INFOFLAGS) & NIIF_ICON_MASK;
        if (kind == NIIF_USER && data.Length >= OFF_BALLOONICON + 4)
        {
            var own = ConvertIcon(new IntPtr(BitConverter.ToInt32(data, OFF_BALLOONICON)));
            if (own != null) item.Icon = own;
        }
        item.Clicked = delegate
        {
            if (!IsWindow(icon.Window)) return;
            AllowSetForegroundWindow(icon.ProcessId);
            SendEvent(icon, NIN_BALLOONUSERCLICK);
        };

        // Reply to the app before building the card
        Dispatcher.UIThread.Post(delegate
        {
            Balloon(item);
            SendEvent(icon, NIN_BALLOONSHOW);
        }, DispatcherPriority.Normal);
    }

    void SendEvent(TrayIcon icon, uint message)
    {
        var p = Native.CursorPosition();
        Send(icon, message, p.X, p.Y);
    }

    static string AppName(TrayIcon icon)
    {
        try
        {
            var path = ProgramPath(icon.ProcessId);
            var name = path.Length > 0 ? FileVersionInfo.GetVersionInfo(path).FileDescription : null;
            if (name != null && name.Trim().Length > 0) return name.Trim();
        }
        catch (Exception)
        {
        }
        return icon.Process;
    }

    TrayIcon Find(IntPtr window, uint id)
    {
        foreach (var i in Icons)
            if (i.Window == window && i.Id == id) return i;
        return null;
    }

    static string ReadString(byte[] data, int offset, int chars)
    {
        var s = Encoding.Unicode.GetString(data, offset, chars * 2);
        var zero = s.IndexOf('\0');
        if (zero >= 0) s = s.Substring(0, zero);
        return s;
    }

    static string ProcessName(uint pid)
    {
        return System.IO.Path.GetFileNameWithoutExtension(ProgramPath(pid)).ToLowerInvariant();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool QueryFullProcessImageNameW(IntPtr process, int flags, StringBuilder path, ref int size);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

    // Process.GetProcessById can pump messages while it waits. That reenters this handler for every new tray icon.
    static string ProgramPath(uint pid)
    {
        var process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (process == IntPtr.Zero) return "";
        try
        {
            var path = new StringBuilder(1024);
            var size = path.Capacity;
            return QueryFullProcessImageNameW(process, 0, path, ref size) ? path.ToString(0, size) : "";
        }
        finally
        {
            CloseHandle(process);
        }
    }

    static IImage ConvertIcon(IntPtr handle)
    {
        if (handle == IntPtr.Zero) return null;
        try
        {
            return ShellIcon.FromHIcon(handle);
        }
        catch (Exception)
        {
            return null;
        }
    }

    void Sweep()
    {
        var removed = false;
        for (var i = Icons.Count - 1; i >= 0; i--)
            if (!IsWindow(Icons[i].Window))
            {
                Icons.RemoveAt(i);
                removed = true;
            }
        if (removed) Raise();

        var gone = false;
        foreach (var w in new List<IntPtr>(Overlays.Keys))
            if (!IsWindow(w))
            {
                Overlays.Remove(w);
                gone = true;
            }
        if (gone && OverlaysChanged != null) OverlaysChanged();
    }

    void Raise()
    {
        if (Changed != null) Changed();
    }

    public void Click(TrayIcon icon, string button, bool doubleClick, int x, int y)
    {
        if (!IsWindow(icon.Window)) return;
        AllowSetForegroundWindow(icon.ProcessId);
        TrayMenus.Watch(icon.ProcessId);

        uint down = 0x201;
        uint up = 0x202;
        uint dbl = 0x203;
        if (button == "right")
        {
            down = 0x204;
            up = 0x205;
            dbl = 0x206;
        }
        else if (button == "middle")
        {
            down = 0x207;
            up = 0x208;
            dbl = 0x209;
        }

        Send(icon, down, x, y);
        Send(icon, up, x, y);
        if (doubleClick) Send(icon, dbl, x, y);

        if (icon.Version >= 4)
        {
            if (button == "left") Send(icon, 0x400, x, y);
            else if (button == "right") Send(icon, 0x7B, x, y);
        }
    }

    void Send(TrayIcon icon, uint message, int x, int y)
    {
        IntPtr wParam;
        IntPtr lParam;
        if (icon.Version >= 4)
        {
            wParam = new IntPtr((x & 0xFFFF) | ((y & 0xFFFF) << 16));
            lParam = new IntPtr((int)((message & 0xFFFF) | ((icon.Id & 0xFFFF) << 16)));
        }
        else
        {
            wParam = new IntPtr((int)icon.Id);
            lParam = new IntPtr((int)message);
        }
        PostMessageW(icon.Window, icon.CallbackMessage, wParam, lParam);
    }
}