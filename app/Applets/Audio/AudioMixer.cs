using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Media;

namespace u5shell;

public partial class AudioHost
{
    public const int Output = 0;
    public const int Input = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct PROPERTYKEY
    {
        public Guid Format;
        public int Id;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Value;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetAt(int index, out PROPERTYKEY key);
        [PreserveSig] int GetValue(ref PROPERTYKEY key, out PROPVARIANT value);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out int count);
        [PreserveSig] int SetMasterVolumeLevel(float level, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(int channel, float level, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(int channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(int channel, out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(int channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    // Undocumented COM interface. Keep the methods in vtable order
    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        [PreserveSig] int GetMixFormat();
        [PreserveSig] int GetDeviceFormat();
        [PreserveSig] int ResetDeviceFormat();
        [PreserveSig] int SetDeviceFormat();
        [PreserveSig] int GetProcessingPeriod();
        [PreserveSig] int SetProcessingPeriod();
        [PreserveSig] int GetShareMode();
        [PreserveSig] int SetShareMode();
        [PreserveSig] int GetPropertyValue();
        [PreserveSig] int SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, int role);
    }

    public class Device
    {
        public string Id;
        public string Name;
        public int Flow;
        public bool Default;
        public float Volume;
        public bool Muted;
        internal object Control;
    }

    public class Stream
    {
        public string Key;
        public string Name;
        public IImage Icon;
        public int Flow;
        public float Volume;
        public bool Muted;
        public bool System;
        internal List<object> Controls = new List<object>();
    }

    class Program
    {
        public string Name;
        public IImage Icon;
    }

    static readonly Dictionary<string, Program> programs = new Dictionary<string, Program>();
    IMMDeviceEnumerator devices;

    IMMDeviceEnumerator Devices
    {
        get
        {
            if (devices == null) devices = (IMMDeviceEnumerator)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")));
            return devices;
        }
    }

    void Failed(string what, Exception e)
    {
        if (Log != null) Log("audio: " + what + " failed " + e.Message);
    }

    internal static bool RefreshVolume(Device device)
    {
        try
        {
            return device.Control is IAudioEndpointVolume volume &&
                volume.GetMasterVolumeLevelScalar(out device.Volume) == 0 && volume.GetMute(out device.Muted) == 0;
        }
        catch (COMException)
        {
            return false;
        }
    }

    // Returns null if there's no default device
    public Device DefaultDevice(int flow)
    {
        try
        {
            IMMDevice device;
            if (Devices.GetDefaultAudioEndpoint(flow, 0, out device) != 0 || device == null) return null;
            var d = ReadDevice(device, flow);
            if (d != null) d.Default = true;
            return d;
        }
        catch (Exception e)
        {
            Failed("default device", e);
            return null;
        }
    }

    public List<Device> ActiveDevices(int flow)
    {
        var result = new List<Device>();
        try
        {
            var standard = DefaultDevice(flow);
            IMMDeviceCollection all;
            int count;
            if (Devices.EnumAudioEndpoints(flow, 1, out all) != 0 || all.GetCount(out count) != 0) return result;
            for (var i = 0; i < count; i++)
            {
                IMMDevice device;
                if (all.Item(i, out device) != 0) continue;
                var d = ReadDevice(device, flow);
                if (d == null) continue;
                d.Default = standard != null && d.Id == standard.Id;
                result.Add(d);
            }
        }
        catch (Exception e)
        {
            Failed("devices", e);
        }
        result.Sort(delegate(Device a, Device b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
        return result;
    }

    Device ReadDevice(IMMDevice device, int flow)
    {
        var d = new Device();
        d.Flow = flow;
        if (device.GetId(out d.Id) != 0) return null;

        var iid = typeof(IAudioEndpointVolume).GUID;
        object control;
        if (device.Activate(ref iid, 23, IntPtr.Zero, out control) != 0) return null;
        d.Control = control;
        var volume = (IAudioEndpointVolume)control;
        volume.GetMasterVolumeLevelScalar(out d.Volume);
        volume.GetMute(out d.Muted);
        d.Name = FriendlyName(device) ?? Locale.Get("audio.device");
        return d;
    }

    static string FriendlyName(IMMDevice device)
    {
        IPropertyStore store;
        if (device.OpenPropertyStore(0, out store) != 0 || store == null) return null;
        var key = new PROPERTYKEY { Format = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
        PROPVARIANT value;
        if (store.GetValue(ref key, out value) != 0) return null;
        // VT_LPWSTR
        var name = value.Type == 31 ? Marshal.PtrToStringUni(value.Value) : null;
        PropVariantClear(ref value);
        return name;
    }

    public void SetVolume(Device d, float level)
    {
        try
        {
            var context = Guid.Empty;
            d.Volume = Math.Max(0, Math.Min(1, level));
            ((IAudioEndpointVolume)d.Control).SetMasterVolumeLevelScalar(d.Volume, ref context);
        }
        catch (Exception e)
        {
            Failed("volume", e);
        }
    }

    public void SetMute(Device d, bool mute)
    {
        try
        {
            var context = Guid.Empty;
            ((IAudioEndpointVolume)d.Control).SetMute(mute, ref context);
            d.Muted = mute;
        }
        catch (Exception e)
        {
            Failed("mute", e);
        }
    }

    // Set the default for all three audio roles
    public void SetDefault(Device d)
    {
        try
        {
            var policy = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")));
            for (var role = 0; role < 3; role++)
            {
                var hr = policy.SetDefaultEndpoint(d.Id, role);
                if (hr != 0 && Log != null) Log("audio: default device failed 0x" + hr.ToString("X8"));
            }
        }
        catch (Exception e)
        {
            Failed("default device", e);
        }
    }

    // Playback and active recording sessions
    public List<Stream> Streams(int flow)
    {
        var found = new Dictionary<string, Stream>();
        try
        {
            IMMDeviceCollection all;
            int count;
            if (Devices.EnumAudioEndpoints(flow, 1, out all) == 0 && all.GetCount(out count) == 0)
                for (var i = 0; i < count; i++)
                {
                    IMMDevice device;
                    if (all.Item(i, out device) != 0) continue;
                    var iid = typeof(IAudioSessionManager2).GUID;
                    object manager;
                    if (device.Activate(ref iid, 23, IntPtr.Zero, out manager) != 0) continue;
                    IAudioSessionEnumerator sessions;
                    if (((IAudioSessionManager2)manager).GetSessionEnumerator(out sessions) != 0) continue;
                    AddStreams(sessions, flow, found);
                }
        }
        catch (Exception e)
        {
            Failed("apps", e);
        }
        var result = new List<Stream>(found.Values);
        // Sort by name after system sounds so dragging a slider never reorders the list
        result.Sort(delegate(Stream a, Stream b)
        {
            if (a.System != b.System) return a.System ? -1 : 1;
            var by = string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            return by != 0 ? by : string.CompareOrdinal(a.Key, b.Key);
        });
        return result;
    }

    static void AddStreams(IAudioSessionEnumerator sessions, int flow, Dictionary<string, Stream> found)
    {
        int count;
        sessions.GetCount(out count);
        for (var i = 0; i < count; i++)
        {
            IAudioSessionControl2 control;
            if (sessions.GetSession(i, out control) != 0 || control == null) continue;
            int state;
            if (control.GetState(out state) != 0 || state == 2) continue;
            // Only show active recording sessions
            if (flow == Input && state != 1) continue;

            var system = control.IsSystemSoundsSession() == 0;
            uint pid;
            if (control.GetProcessId(out pid) != 0) pid = 0;
            if (!system && pid == 0) continue;

            var path = system ? null : PathOf(pid);
            // An unnamed session may outlive its process
            string given = null;
            if (!system && path == null && (control.GetDisplayName(out given) != 0 || string.IsNullOrEmpty(given) || given[0] == '@')) continue;
            var key = system ? "system" : path != null ? path.ToLowerInvariant() : pid.ToString();
            Stream s;
            if (!found.TryGetValue(key, out s))
            {
                s = new Stream { Key = key, Flow = flow, System = system };
                if (system) s.Name = Locale.Get("audio.system");
                else if (path == null) s.Name = given;
                else
                {
                    var program = Describe(path);
                    s.Name = program.Name;
                    s.Icon = program.Icon;
                }
                var first = (ISimpleAudioVolume)control;
                first.GetMasterVolume(out s.Volume);
                bool muted;
                s.Muted = first.GetMute(out muted) == 0 && muted;
                found[key] = s;
            }
            else
            {
                var other = (ISimpleAudioVolume)control;
                float level;
                if (other.GetMasterVolume(out level) == 0) s.Volume = Math.Max(s.Volume, level);
                bool muted;
                if (other.GetMute(out muted) == 0 && !muted) s.Muted = false;
            }
            s.Controls.Add(control);
        }
    }

    // Cache the program name and icon
    static Program Describe(string path)
    {
        Program p;
        if (programs.TryGetValue(path, out p)) return p;
        p = new Program();
        try
        {
            var name = FileVersionInfo.GetVersionInfo(path).FileDescription;
            if (!string.IsNullOrWhiteSpace(name)) p.Name = name.Trim();
        }
        catch (Exception)
        {
        }
        if (p.Name == null) p.Name = System.IO.Path.GetFileNameWithoutExtension(path);
        p.Icon = ShellIcon.FromPath(path, 32);
        programs[path] = p;
        return p;
    }

    static string PathOf(uint pid)
    {
        //PROCESS_QUERY_LIMITED_INFORMATION also works for elevated apps
        var process = OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageNameW(process, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    public void SetVolume(Stream s, float level)
    {
        var context = Guid.Empty;
        s.Volume = Math.Max(0, Math.Min(1, level));
        foreach (var control in s.Controls)
        {
            try
            {
                ((ISimpleAudioVolume)control).SetMasterVolume(s.Volume, ref context);
            }
            catch (Exception e)
            {
                Failed("app volume", e);
            }
        }
    }

    public void SetMute(Stream s, bool mute)
    {
        var context = Guid.Empty;
        foreach (var control in s.Controls)
        {
            try
            {
                ((ISimpleAudioVolume)control).SetMute(mute, ref context);
            }
            catch (Exception e)
            {
                Failed("app mute", e);
            }
        }
        s.Muted = mute;
    }

    [DllImport("ole32.dll")]
    static extern int PropVariantClear(ref PROPVARIANT value);

    [DllImport("kernel32.dll")]
    static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags, StringBuilder name, ref int size);
}