using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Threading;
using Microsoft.Win32.SafeHandles;

namespace u5shell;

class Drive
{
    public int Disk;
    public string Model = "";
    // Example "E:, F:"
    public string Letters = "";
    public string Label = "";

    public string Name
    {
        get
        {
            var name = Label.Length > 0 ? Label : Model.Length > 0 ? Model : Locale.Get("devices.removable");
            return Letters.Length > 0 ? name + " (" + Letters + ")" : name;
        }
    }
}

static class DeviceHost
{
    public static Action<string> Log;
    public static event Action Changed;
    public static event Action<NotificationItem> Notify;

    public static List<Drive> Drives = new List<Drive>();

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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string name);

    static IntPtr hwnd = IntPtr.Zero;
    static WndProcDelegate proc;
    static DispatcherTimer timer;
    static bool scanning;
    static bool again;

    static void Write(string s)
    {
        if (Log != null) Log("devices: " + s);
    }

    public static void Start()
    {
        if (hwnd != IntPtr.Zero) return;

        // Only top-level windows get device broadcasts
        proc = new WndProcDelegate(OnMessage);
        var instance = GetModuleHandleW(null);
        var c = new WNDCLASS();
        c.lpfnWndProc = Marshal.GetFunctionPointerForDelegate(proc);
        c.hInstance = instance;
        c.lpszClassName = "u5shell.Devices";
        if (RegisterClassW(ref c) == 0)
        {
            Write("no device window, error " + Marshal.GetLastWin32Error());
            return;
        }
        hwnd = CreateWindowExW(Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE, "u5shell.Devices", "", 0x80000000, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        if (hwnd == IntPtr.Zero)
        {
            Write("no device window, error " + Marshal.GetLastWin32Error());
            UnregisterClassW("u5shell.Devices", instance);
            return;
        }

        timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(500);
        timer.Tick += delegate
        {
            timer.Stop();
            Scan();
        };
        Scan();
    }

    public static void Stop()
    {
        if (hwnd == IntPtr.Zero) return;
        if (timer != null) timer.Stop();
        DestroyWindow(hwnd);
        hwnd = IntPtr.Zero;
        timer = null;
        UnregisterClassW("u5shell.Devices", GetModuleHandleW(null));
    }

    static IntPtr OnMessage(IntPtr h, uint msg, IntPtr wParam, IntPtr lParam)
    {
        // WM_DEVICECHANGE
        if (msg == 0x219) Later();
        return DefWindowProcW(h, msg, wParam, lParam);
    }

    static void Later()
    {
        if (hwnd == IntPtr.Zero || timer == null) return;
        timer.Stop();
        timer.Start();
    }

    static void Scan()
    {
        if (hwnd == IntPtr.Zero) return;
        if (scanning)
        {
            again = true;
            return;
        }
        scanning = true;
        Task.Run(delegate
        {
            List<Drive> found = null;
            try
            {
                // USB, SD, MMC
                found = List(delegate(int bus) { return bus == 7 || bus == 12 || bus == 13; });
            }
            catch (Exception e)
            {
                Write(e.Message);
            }
            Dispatcher.UIThread.Post(delegate
            {
                scanning = false;
                if (found != null && hwnd != IntPtr.Zero)
                {
                    Drives = found;
                    if (Changed != null) Changed();
                }
                if (again)
                {
                    again = false;
                    Later();
                }
            }, DispatcherPriority.Normal);
        });
    }

    public static void Eject(Drive drive)
    {
        Task.Run(delegate
        {
            var done = false;
            try
            {
                done = EjectDisk(drive.Disk);
            }
            catch (Exception e)
            {
                Write(e.Message);
            }
            Dispatcher.UIThread.Post(delegate
            {
                if (done) Say(Locale.Get("devices.safe"), Locale.Format("devices.unplug", drive.Name));
                else Say(Locale.Format("devices.error", drive.Name), Locale.Get("devices.in-use"));
                Later();
            }, DispatcherPriority.Normal);
        });
    }

    static void Say(string title, string body)
    {
        Write(title);
        if (Notify != null) Notify(new NotificationItem(0, Locale.Get("devices.title"), title, body, DateTime.Now));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr FindFirstVolumeW(StringBuilder name, int length);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool FindNextVolumeW(IntPtr find, StringBuilder name, int length);

    [DllImport("kernel32.dll")]
    static extern bool FindVolumeClose(IntPtr find);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);

    [DllImport("kernel32.dll")]
    static extern bool DeviceIoControl(SafeFileHandle h, uint code, byte[] input, int inputSize, byte[] output, int outputSize, out int returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetVolumePathNamesForVolumeNameW(string volume, char[] names, int length, out int needed);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeInformationW(string root, StringBuilder label, int labelSize, out uint serial, out uint maxName, out uint flags, StringBuilder system, int systemSize);

    [DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint mode);

    static SafeFileHandle Open(string name)
    {
        // Device queries work with zero access rights
        return CreateFileW(name, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
    }

    // Reject non-disk devices
    static bool Number(SafeFileHandle h, out int disk)
    {
        disk = -1;
        var number = new byte[12];
        int returned;
        if (!DeviceIoControl(h, 0x2D1080, null, 0, number, number.Length, out returned, IntPtr.Zero)) return false;
        disk = BitConverter.ToInt32(number, 4);
        return BitConverter.ToInt32(number, 0) == 7;
    }

    // Match volumes to disks by bus type
    static List<Drive> List(Predicate<int> wanted)
    {
        // Suppress the insert-disk dialog for empty readers
        SetErrorMode(1);
        var list = new List<Drive>();
        var system = -1;
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var name = new StringBuilder(260);
        var find = FindFirstVolumeW(name, name.Capacity);
        if (find == new IntPtr(-1)) return list;
        try
        {
            do
            {
                var path = name.ToString();
                int disk;
                string model;
                using (var h = Open(path.TrimEnd('\\')))
                {
                    var info = new byte[1024];
                    int returned;
                    if (h.IsInvalid || !DeviceIoControl(h, 0x2D1400, new byte[12], 12, info, info.Length, out returned, IntPtr.Zero) || returned < 32) continue;
                    if (!wanted(BitConverter.ToInt32(info, 28)) || !Number(h, out disk)) continue;
                    model = (Text(info, 12) + " " + Text(info, 16)).Trim();
                }

                var label = new StringBuilder(261);
                var format = new StringBuilder(261);
                uint serial, maxName, flags;
                var readable = GetVolumeInformationW(path, label, label.Capacity, out serial, out maxName, out flags, format, format.Capacity);
                // ERROR_NOT_READY
                if (!readable && Marshal.GetLastWin32Error() == 21) continue;

                var drive = list.Find(delegate(Drive d) { return d.Disk == disk; });
                if (drive == null)
                {
                    drive = new Drive { Disk = disk, Model = model };
                    list.Add(drive);
                }
                if (drive.Label.Length == 0) drive.Label = label.ToString();

                var mounts = new char[1024];
                int needed;
                if (!GetVolumePathNamesForVolumeNameW(path, mounts, mounts.Length, out needed)) continue;
                foreach (var mount in new string(mounts, 0, needed).Split(new char[] { '\0' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (mount.Length != 3) continue;
                    if (windows.StartsWith(mount, StringComparison.OrdinalIgnoreCase)) system = disk;
                    drive.Letters += (drive.Letters.Length > 0 ? ", " : "") + mount.Substring(0, 2);
                }
            }
            while (FindNextVolumeW(find, name, name.Capacity));
        }
        finally
        {
            FindVolumeClose(find);
        }
        // Never eject the drive running Windows
        list.RemoveAll(delegate(Drive d) { return d.Disk == system; });
        list.Sort(delegate(Drive a, Drive b) { return a.Disk - b.Disk; });
        return list;
    }

    // Read a string using the offset in the device descriptor
    static string Text(byte[] info, int at)
    {
        var start = BitConverter.ToInt32(info, at);
        if (start <= 0 || start >= info.Length) return "";
        var end = start;
        while (end < info.Length && info[end] != 0) end++;
        return Encoding.ASCII.GetString(info, start, end - start).Trim();
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DeviceData
    {
        public int Size;
        public Guid Class;
        public int Instance;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct InterfaceData
    {
        public int Size;
        public Guid Class;
        public int Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SetupDiGetClassDevsW(ref Guid cls, IntPtr enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll")]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device, ref Guid cls, int index, ref InterfaceData data);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode)]
    static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr set, ref InterfaceData data, IntPtr detail, int size, out int needed, ref DeviceData device);

    [DllImport("setupapi.dll")]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    [DllImport("cfgmgr32.dll")]
    static extern int CM_Get_Parent(out int parent, int instance, int flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    static extern int CM_Request_Device_EjectW(int instance, out int veto, StringBuilder vetoName, int length, int flags);

    // Eject the disk's parent device
    static bool EjectDisk(int disk)
    {
        var instance = DeviceOfDisk(disk);
        int parent;
        if (instance == 0 || CM_Get_Parent(out parent, instance, 0) != 0) return false;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            int veto;
            var by = new StringBuilder(260);
            var result = CM_Request_Device_EjectW(parent, out veto, by, by.Capacity, 0);
            if (result == 0 && veto == 0) return true;
            Write("eject refused, " + result + " " + veto + " " + by);
            System.Threading.Thread.Sleep(500);
        }
        return false;
    }

    static int DeviceOfDisk(int disk)
    {
        var cls = new Guid("53f56307-b6bf-11d0-94f2-00a0c91efb8b");
        var set = SetupDiGetClassDevsW(ref cls, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (set == new IntPtr(-1)) return 0;
        try
        {
            var data = new InterfaceData();
            data.Size = Marshal.SizeOf(typeof(InterfaceData));
            for (var i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref cls, i, ref data); i++)
            {
                var device = new DeviceData();
                device.Size = Marshal.SizeOf(typeof(DeviceData));
                var detail = Marshal.AllocHGlobal(2048);
                try
                {
                    //  The size includes one character. The path starts right after cbSize.
                    Marshal.WriteInt32(detail, IntPtr.Size == 8 ? 8 : 6);
                    int needed;
                    if (!SetupDiGetDeviceInterfaceDetailW(set, ref data, detail, 2048, out needed, ref device)) continue;
                    using (var h = Open(Marshal.PtrToStringUni(detail + 4)))
                    {
                        int number;
                        if (!h.IsInvalid && Number(h, out number) && number == disk) return device.Instance;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detail);
                }
            }
            return 0;
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
    }
}