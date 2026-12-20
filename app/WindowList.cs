using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Media;

namespace u5shell;

public class WindowInfo
{
    public IntPtr Handle;
    public string Title = "";
    public string AppName = "";
    public string Path = "";
    public uint Pid;
    public IImage Icon;
    public bool Minimized;
    // AppUserModelID from the window or its process
    public string AppId = "";
    // Taskbar group ID
    public string ShellId = "";
    public bool Packaged;
    public string Screen = "";
}

public static class WindowList
{
    delegate bool EnumProc(IntPtr h, IntPtr l);

    [DllImport("user32.dll")]
    static extern bool EnumWindows(EnumProc p, IntPtr l);

    [DllImport("user32.dll")]
    static extern bool IsWindowVisible(IntPtr h);

    [DllImport("user32.dll")]
    static extern bool IsIconic(IntPtr h);

    [DllImport("user32.dll")]
    static extern IntPtr GetWindow(IntPtr h, uint cmd);

    [DllImport("user32.dll")]
    static extern int GetWindowTextLengthW(IntPtr h);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);

    [DllImport("user32.dll")]
    static extern int GetWindowLong(IntPtr h, int index);

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")]
    static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam, uint flags, uint timeout, out IntPtr result);

    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")]
    static extern IntPtr GetClassLongPtr(IntPtr h, int index);

    [DllImport("dwmapi.dll")]
    static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);

    [DllImport("kernel32.dll")]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetApplicationUserModelId(IntPtr process, ref int length, StringBuilder id);

    [DllImport("shell32.dll")]
    static extern int SHGetPropertyStoreForWindow(IntPtr h, ref Guid riid, out IPropertyStore store);

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PROPVARIANT value);

    [DllImport("user32.dll")]
    static extern bool IsZoomed(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public int minX;
        public int minY;
        public int maxX;
        public int maxY;
        public RECT normal;
    }

    [DllImport("user32.dll")]
    static extern bool GetWindowPlacement(IntPtr h, ref WINDOWPLACEMENT p);

    [DllImport("user32.dll")]
    static extern bool GetWindowRect(IntPtr h, out RECT r);

    const int GWL_EXSTYLE = -20;
    const int WS_EX_TOOLWINDOW = 0x80;
    const int WS_EX_APPWINDOW = 0x40000;
    const int WS_EX_NOACTIVATE = 0x08000000;

    static Dictionary<string, string> appNames = new Dictionary<string, string>();

    //Minimized windows can stay at -32000 during restore. Use the restore bounds or they'll land on the leftmost monitor.
    public static string ScreenOf(IntPtr h)
    {
        RECT r;
        if (GetWindowRect(h, out r) && r.left <= -30000)
        {
            var p = new WINDOWPLACEMENT();
            p.length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
            if (GetWindowPlacement(h, ref p))
                return ScreenService.DeviceNameFromRect(p.normal.left, p.normal.top, p.normal.right, p.normal.bottom);
        }
        return ScreenService.DeviceNameFromWindow(h);
    }

    public static bool IsMaximized(IntPtr h)
    {
        return IsZoomed(h);
    }

    static string ClassOf(IntPtr h)
    {
        var sb = new StringBuilder(128);
        GetClassNameW(h, sb, 128);
        return sb.ToString();
    }

    static bool Listed(IntPtr h, uint self)
    {
        if (!IsWindowVisible(h)) return false;
        uint pid;
        GetWindowThreadProcessId(h, out pid);
        if (pid == self) return false;
        if (GetWindowTextLengthW(h) == 0) return false;

        var style = GetWindowLong(h, GWL_EXSTYLE);
        var appWindow = (style & WS_EX_APPWINDOW) != 0;
        if ((style & WS_EX_TOOLWINDOW) != 0 && !appWindow) return false;
        if ((style & WS_EX_NOACTIVATE) != 0 && !appWindow) return false;
        if (GetWindow(h, 4) != IntPtr.Zero && !appWindow) return false;

        int cloaked;
        if (DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return false;

        var cls = ClassOf(h);
        if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd") return false;
        return true;
    }

    public static List<WindowInfo> Enumerate()
    {
        return Enumerate(new Dictionary<IntPtr, IImage>());
    }

    internal static List<IntPtr> OrderedHandles()
    {
        var self = (uint)Environment.ProcessId;
        var handles = new List<IntPtr>();
        EnumWindows(delegate(IntPtr h, IntPtr l)
        {
            if (Listed(h, self)) handles.Add(h);
            return true;
        }, IntPtr.Zero);

        return handles;
    }

    internal static List<WindowInfo> ForSwitcher(List<TaskWindow> tasks)
    {
        var known = new Dictionary<IntPtr, WindowInfo>();
        foreach (var task in tasks) known[task.Info.Handle] = task.Info;
        var windows = new List<WindowInfo>();
        foreach (var handle in OrderedHandles())
        {
            GetWindowThreadProcessId(handle, out var pid);
            if (!known.TryGetValue(handle, out var info) || info.Pid != pid)
            {
                var title = new StringBuilder(512);
                GetWindowTextW(handle, title, title.Capacity);
                info = new WindowInfo { Handle = handle, Pid = pid, Title = title.ToString(), Minimized = IsIconic(handle) };
            }
            windows.Add(info);
        }
        return windows;
    }

    public static List<WindowInfo> Enumerate(Dictionary<IntPtr, IImage> knownIcons)
    {
        var list = new List<WindowInfo>();
        foreach (var h in OrderedHandles())
        {
            var w = new WindowInfo();
            w.Handle = h;
            var title = new StringBuilder(512);
            GetWindowTextW(h, title, 512);
            w.Title = title.ToString();
            GetWindowThreadProcessId(h, out w.Pid);
            ReadProcess(w);
            var windowId = WindowAppId(h);
            if (windowId.Length > 0) w.AppId = windowId;
            w.ShellId = AppIds.OfWindow(h);
            w.Screen = ScreenOf(h);
            w.AppName = AppName(w.Path, w.Title);
            w.Minimized = IsIconic(h);
            if (!knownIcons.TryGetValue(h, out w.Icon)) w.Icon = IconOf(h, w);
            list.Add(w);
        }
        return list;
    }

    static bool IsStoreFrame(string path)
    {
        return path.EndsWith("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
    }

    static void ReadProcess(WindowInfo w)
    {
        var p = OpenProcess(0x1000, false, w.Pid);
        if (p == IntPtr.Zero) return;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            if (QueryFullProcessImageNameW(p, 0, sb, ref size)) w.Path = sb.ToString();
            w.Packaged = IsStoreFrame(w.Path);

            var id = new StringBuilder(256);
            var length = id.Capacity;
            if (GetApplicationUserModelId(p, ref length, id) == 0)
            {
                w.AppId = id.ToString();
                w.Packaged = true;
            }
        }
        finally
        {
            CloseHandle(p);
        }
    }

    static string WindowAppId(IntPtr h)
    {
        IPropertyStore store = null;
        try
        {
            var iid = typeof(IPropertyStore).GUID;
            if (SHGetPropertyStoreForWindow(h, ref iid, out store) != 0 || store == null) return "";
            var key = new PROPERTYKEY();
            key.fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3");
            key.pid = 5;
            PROPVARIANT value;
            if (store.GetValue(ref key, out value) != 0) return "";
            var id = value.vt == 31 ? Marshal.PtrToStringUni(value.p) : "";
            PropVariantClear(ref value);
            return id;
        }
        finally
        {
            if (store != null) Marshal.ReleaseComObject(store);
        }
    }

    static string AppName(string path, string title)
    {
        if (path.Length == 0 || IsStoreFrame(path)) return title;
        string cached;
        lock (appNames)
            if (appNames.TryGetValue(path, out cached)) return cached;

        var name = "";
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrEmpty(info.FileDescription)) name = info.FileDescription.Trim();
            else if (!string.IsNullOrEmpty(info.ProductName)) name = info.ProductName.Trim();
        }
        catch (Exception)
        {
        }
        if (name.Length == 0) name = System.IO.Path.GetFileNameWithoutExtension(path);
        lock (appNames)
            appNames[path] = name;
        return name;
    }

    static IImage IconOf(IntPtr h, WindowInfo w)
    {
        var path = w.Path;
        if (IsStoreFrame(path) && w.AppId.Length > 0)
        {
            var store = ShellIcon.Get(w.AppId, 48);
            if (store != null) return store;
        }

        var icon = IntPtr.Zero;
        IntPtr result;
        if (SendMessageTimeout(h, 0x7F, new IntPtr(1), IntPtr.Zero, 2, 80, out result) != IntPtr.Zero) icon = result;
        if (icon == IntPtr.Zero && SendMessageTimeout(h, 0x7F, new IntPtr(2), IntPtr.Zero, 2, 80, out result) != IntPtr.Zero) icon = result;
        if (icon == IntPtr.Zero) icon = GetClassLongPtr(h, -14);
        try
        {
            if (icon != IntPtr.Zero)
            {
                return ShellIcon.FromHIcon(icon);
            }
            if (path.Length > 0)
            {
                using (var ico = Icon.ExtractAssociatedIcon(path))
                {
                    if (ico != null)
                    {
                        return ShellIcon.FromHIcon(ico.Handle);
                    }
                }
            }
        }
        catch (Exception)
        {
        }
        return null;
    }
}