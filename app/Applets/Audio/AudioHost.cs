using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Avalonia.Threading;

namespace u5shell;

public partial class AudioHost
{
    public static AudioHost Instance = new AudioHost();

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int Item(int index, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr group, int flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr group, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid context);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid context);
        [PreserveSig] int GetGroupingParam(out Guid group);
        [PreserveSig] int SetGroupingParam(ref Guid group, ref Guid context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference(bool optOut);
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    public class Session
    {
        public uint Pid;
        public bool Active;
        public bool Muted;
        // Recently audible
        public bool Audible;
        public List<uint> Chain = new List<uint>();
        internal string Id;
        internal object Control;
    }

    public class AppAudio
    {
        public bool Playing;
        public bool Muted;
        internal List<Session> Sessions = new List<Session>();
    }

    public Action<string> Log;
    public event Action Changed;
    public List<Session> Sessions = new List<Session>();

    //Keep the indicator on across short pauses
    const int ListenMs = 200;
    const int HoldMs = 2000;
    const float Silence = 0.0001f;

    int users;
    int ticks;
    DispatcherTimer timer;
    string signature = "";
    // Last audible tick per session
    Dictionary<string, long> heard = new Dictionary<string, long>();

    public void Start()
    {
        users++;
        if (timer != null) return;
        timer = new DispatcherTimer();
        timer.Interval = TimeSpan.FromMilliseconds(ListenMs);
        // Scan sessions once a second. Only read levels between scans
        timer.Tick += delegate
        {
            if (++ticks % (1000 / ListenMs) == 0) Poll();
            else Listen();
        };
        timer.Start();
        Poll();
    }

    public void Stop()
    {
        if (--users > 0 || timer == null) return;
        timer.Stop();
        timer = null;
    }

    void Poll()
    {
        var found = new List<Session>();
        try
        {
            Read(found);
        }
        catch (Exception e)
        {
            if (Log != null && signature != "error") Log("audio: " + e.Message);
            signature = "error";
            return;
        }

        Sessions = found;
        Listen();
    }

    void Listen()
    {
        var now = Environment.TickCount64;
        var sb = new System.Text.StringBuilder();
        foreach (var s in Sessions)
        {
            float peak;
            try
            {
                if (s.Active && ((IAudioMeterInformation)s.Control).GetPeakValue(out peak) == 0 && peak > Silence)
                    heard[s.Id] = now;
            }
            catch (Exception e)
            {
                if (Log != null) Log("audio: level failed " + e.Message);
            }
            long last;
            s.Audible = heard.TryGetValue(s.Id, out last) && now - last < HoldMs;
            sb.Append(s.Pid).Append(s.Audible ? 'a' : 'i').Append(s.Muted ? 'm' : 'u').Append(' ');
        }
        if (sb.ToString() == signature) return;
        signature = sb.ToString();
        if (Changed != null) Changed();
    }

    void Read(List<Session> found)
    {
        // Check all outputs. An app is muted only if every session is muted
        IMMDeviceCollection devices;
        int deviceCount;
        if (Devices.EnumAudioEndpoints(0, 1, out devices) != 0 || devices.GetCount(out deviceCount) != 0) return;

        Dictionary<uint, uint> parents = null;
        for (var d = 0; d < deviceCount; d++)
        {
            IMMDevice device;
            if (devices.Item(d, out device) != 0) continue;
            var iid = typeof(IAudioSessionManager2).GUID;
            object manager;
            if (device.Activate(ref iid, 23, IntPtr.Zero, out manager) != 0) continue;
            IAudioSessionEnumerator sessions;
            if (((IAudioSessionManager2)manager).GetSessionEnumerator(out sessions) != 0) continue;
            ReadSessions(sessions, found, ref parents);
        }
    }

    void ReadSessions(IAudioSessionEnumerator sessions, List<Session> found, ref Dictionary<uint, uint> parents)
    {
        int count;
        sessions.GetCount(out count);
        for (var i = 0; i < count; i++)
        {
            IAudioSessionControl2 control;
            if (sessions.GetSession(i, out control) != 0 || control == null) continue;
            uint pid;
            int state;
            // System sounds have no app PID
            if (control.GetProcessId(out pid) != 0 || pid == 0 || control.GetState(out state) != 0) continue;
            // Windows keeps expired sessions around
            if (state == 2) continue;

            var s = new Session();
            s.Pid = pid;
            s.Active = state == 1;
            s.Control = control;
            if (control.GetSessionInstanceIdentifier(out s.Id) != 0 || s.Id == null) s.Id = pid.ToString();
            bool muted;
            if (((ISimpleAudioVolume)control).GetMute(out muted) == 0) s.Muted = muted;
            var old = Sessions.Find(x => x.Pid == pid && x.Id == s.Id);
            if (old != null)
            {
                s.Chain = old.Chain;
                found.Add(s);
                continue;
            }
            if (parents == null) parents = ParentMap();
            var at = pid;
            for (var depth = 0; depth < 8; depth++)
            {
                s.Chain.Add(at);
                if (!parents.TryGetValue(at, out at) || at == 0) break;
            }
            found.Add(s);
        }
    }
    public AppAudio For(ICollection<uint> pids)
    {
        AppAudio result = null;
        foreach (var s in Sessions)
        {
            var mine = false;
            foreach (var p in s.Chain)
                if (pids.Contains(p)) mine = true;
            if (!mine) continue;
            if (result == null) result = new AppAudio();
            result.Sessions.Add(s);
            if (s.Audible) result.Playing = true;
        }
        if (result != null)
        {
            result.Muted = result.Sessions.TrueForAll(delegate(Session s) { return s.Muted; });
            //  Keep muted apps visible even when silent
            if (!result.Playing && !result.Muted) return null;
        }
        return result;
    }

    public void ToggleMute(AppAudio audio)
    {
        var mute = !audio.Muted;
        var context = Guid.Empty;
        foreach (var s in audio.Sessions)
        {
            try
            {
                ((ISimpleAudioVolume)s.Control).SetMute(mute, ref context);
                s.Muted = mute;
            }
            catch (Exception e)
            {
                if (Log != null) Log("audio: mute failed " + e.Message);
            }
        }
        signature = "";
        Poll();
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32 entry);

    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    static Dictionary<uint, uint> ParentMap()
    {
        var map = new Dictionary<uint, uint>();
        var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == new IntPtr(-1)) return map;
        try
        {
            var e = new PROCESSENTRY32();
            e.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
            for (var ok = Process32FirstW(snapshot, ref e); ok; ok = Process32NextW(snapshot, ref e))
                map[e.th32ProcessID] = e.th32ParentProcessID;
        }
        finally
        {
            CloseHandle(snapshot);
        }
        return map;
    }
}