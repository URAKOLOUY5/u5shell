using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Avalonia.Threading;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;
using NetInfo = Windows.Networking.Connectivity.NetworkInformation;

namespace u5shell;

public class NetworkHost
{
    public static readonly NetworkHost Instance = new NetworkHost();

    public enum Kind { None, Wifi, Wired }
    public enum Reach { None, Local, Limited, Internet }

    public class WifiNetwork
    {
        public Guid Interface;
        public string Ssid = "";
        public byte[] SsidBytes = new byte[0];
        //Empty for unsaved networks
        public string Profile = "";
        public int Signal;
        public bool Secure;
        public bool Connected;
        public int Auth;
        public int Cipher;
        public bool Connectable;
        public bool Saved { get { return Profile.Length > 0; } }
        // Settings handles enterprise credentials and certificates
        public bool Enterprise { get { return Auth == 3 || Auth == 6 || Auth == 8 || Auth == 11; } }
    }

    public class Wired
    {
        public string Id = "";
        public string Name = "";
        public string Description = "";
        public bool Up;
        public long Speed;
    }
    public class Status
    {
        public Kind Kind;
        public Reach Reach;
        public string Name = "";
        public int Signal;
    }

    public class Details
    {
        public List<KeyValuePair<string, string>> Lines = new List<KeyValuePair<string, string>>();

        public void Add(string name, string value)
        {
            if (!string.IsNullOrEmpty(value)) Lines.Add(new KeyValuePair<string, string>(name, value));
        }
    }

    public class Traffic
    {
        public const int Samples = 60;
        public List<double> Down = new List<double>();
        public List<double> Up = new List<double>();
        public long LastDown = -1;
        public long LastUp = -1;
        public double DownRate { get { return Down.Count > 0 ? Down[Down.Count - 1] : 0; } }
        public double UpRate { get { return Up.Count > 0 ? Up[Up.Count - 1] : 0; } }
    }

    public Action<string> Log;
    public event Action Changed;
    public event Action<string, string> Failed;

    public List<WifiNetwork> Networks = new List<WifiNetwork>();
    public List<Wired> WiredAdapters = new List<Wired>();
    public Status Current = new Status();
    public bool WifiPresent;
    public bool WifiOn;
    public bool LocationDenied;
    // Some systems have no radio manager
    public bool AirplaneSupported;
    public bool Airplane;
    public string Connecting = "";

    Dictionary<string, Traffic> traffic = new Dictionary<string, Traffic>();
    DateTime lastSample;
    IRadioManager radioManager;
    bool airplaneTried;
    Dictionary<string, DateTime> lastUsed = new Dictionary<string, DateTime>();
    DateTime lastUsedRead;

    IntPtr handle;
    bool opened;
    Dispatcher dispatcher;
    WlanNotify notify;
    Radio wifiRadio;
    bool radioAsked;
    // Remove newly created profiles if authentication fails
    HashSet<string> fresh = new HashSet<string>();
    DispatcherTimer settle;
    DispatcherTimer poll;
    Dictionary<string, Reach> reach = new Dictionary<string, Reach>();

    NetworkHost()
    {
    }

    void Say(string text)
    {
        if (Log != null) Log("network: " + text);
    }

    // Initialize once on the UI thread
    void Start()
    {
        if (dispatcher != null) return;
        dispatcher = Dispatcher.UIThread;
        settle = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        settle.Interval = TimeSpan.FromMilliseconds(250);
        settle.Tick += delegate
        {
            settle.Stop();
            Update();
        };
        try
        {
            uint version;
            var result = WlanOpenHandle(2, IntPtr.Zero, out version, out handle);
            opened = result == 0;
            if (!opened) Say("no WLAN service (" + result + ")");
            else
            {
                notify = OnNotify;
                uint previous;
                WlanRegisterNotification(handle, WLAN_NOTIFICATION_SOURCE_ACM, true, notify, IntPtr.Zero, IntPtr.Zero, out previous);
            }
        }
        catch (Exception e)
        {
            Say("WLAN: " + e.Message);
        }
        try
        {
            NetInfo.NetworkStatusChanged += delegate { Soon(); };
        }
        catch (Exception e)
        {
            Say("status events: " + e.Message);
        }
        NetworkChange.NetworkAddressChanged += delegate { Soon(); };
        poll = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
        poll.Interval = TimeSpan.FromSeconds(30);
        poll.Tick += delegate { if (Changed != null) Update(); };
        poll.Start();
        FindRadio();
    }

    // Group nearby events into one refresh
    void Soon()
    {
        Dispatcher.UIThread.Post(delegate
        {
            settle.Stop();
            settle.Start();
        });
    }

    async void FindRadio()
    {
        try
        {
            if (!radioAsked)
            {
                radioAsked = true;
                await Radio.RequestAccessAsync();
            }
            foreach (var r in await Radio.GetRadiosAsync())
            {
                if (r.Kind != RadioKind.WiFi) continue;
                wifiRadio = r;
                r.StateChanged += delegate { Soon(); };
                break;
            }
            Update();
        }
        catch (Exception e)
        {
            Say("radios: " + e.Message);
        }
    }

    public void Update()
    {
        Start();
        ReadReach();
        ReadWired();
        ReadWifi();
        ReadCurrent();
        ReadAirplane();
        if (Changed != null) Changed();
    }

    void ReadAirplane()
    {
        if (!airplaneTried)
        {
            airplaneTried = true;
            try
            {
                var type = Type.GetTypeFromCLSID(new Guid("581333F6-28DB-41BE-BC7A-FF201F12F3F6"));
                if (type != null) radioManager = Activator.CreateInstance(type) as IRadioManager;
            }
            catch (Exception e)
            {
                Say("radio manager: " + e.Message);
            }
        }
        if (radioManager == null) return;
        try
        {
            int enabled, hardware, reason;
            if (radioManager.GetSystemRadioState(out enabled, out hardware, out reason) != 0) return;
            AirplaneSupported = true;
            // Airplane mode turns the system radios off
            Airplane = enabled == 0;
        }
        catch (Exception e)
        {
            Say("airplane mode: " + e.Message);
            radioManager = null;
            AirplaneSupported = false;
        }
    }

    public void SetAirplane(bool on)
    {
        Start();
        if (radioManager == null) return;
        try
        {
            var result = radioManager.SetSystemRadioState(on ? 0 : 1);
            if (result != 0) Say("airplane mode " + result);
        }
        catch (Exception e)
        {
            Say("airplane mode: " + e.Message);
        }
        Update();
    }

    internal void SampleTraffic(bool reset = false)
    {
        if (reset) traffic.Clear();
        var now = DateTime.UtcNow;
        var seconds = lastSample == default(DateTime) ? 1 : Math.Max(0.2, (now - lastSample).TotalSeconds);
        lastSample = now;
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (n.OperationalStatus != OperationalStatus.Up) continue;
                var stats = n.GetIPStatistics();
                var id = n.Id.ToUpperInvariant();
                Traffic t;
                if (!traffic.TryGetValue(id, out t))
                {
                    t = new Traffic();
                    traffic[id] = t;
                }
                long down = stats.BytesReceived, up = stats.BytesSent;
                if (t.LastDown >= 0)
                {
                    t.Down.Add(Math.Max(0, (down - t.LastDown) / seconds));
                    t.Up.Add(Math.Max(0, (up - t.LastUp) / seconds));
                    if (t.Down.Count > Traffic.Samples) t.Down.RemoveAt(0);
                    if (t.Up.Count > Traffic.Samples) t.Up.RemoveAt(0);
                }
                t.LastDown = down;
                t.LastUp = up;
            }
        }
        catch (Exception e)
        {
            Say("traffic: " + e.Message);
        }
    }

    public Traffic TrafficOf(NetworkHost.WifiNetwork wifi, NetworkHost.Wired wired)
    {
        var id = wifi != null ? wifi.Interface.ToString("B") : wired.Id;
        Traffic t;
        return traffic.TryGetValue(id.ToUpperInvariant(), out t) ? t : null;
    }

    // Examples 512 B/s, 12.3 KiB/s, 1.4 MiB/s
    public static string Rate(double bytes)
    {
        if (bytes < 1024) return Locale.Format("network.bytes", Math.Round(bytes));
        if (bytes < 1024 * 1024) return Locale.Format("network.kib", (bytes / 1024).ToString("0.0"));
        if (bytes < 1024.0 * 1024 * 1024) return Locale.Format("network.mib", (bytes / 1024 / 1024).ToString("0.0"));
        return Locale.Format("network.gib", (bytes / 1024 / 1024 / 1024).ToString("0.0"));
    }

    // Look up the profile GUID in the network signature
    void ReadLastUsed()
    {
        if ((DateTime.UtcNow - lastUsedRead).TotalSeconds < 30) return;
        lastUsedRead = DateTime.UtcNow;
        lastUsed.Clear();
        const string list = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\NetworkList\";
        try
        {
            using (var signatures = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(list + @"Signatures\Unmanaged"))
            using (var profiles = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(list + "Profiles"))
            {
                if (signatures == null || profiles == null) return;
                foreach (var name in signatures.GetSubKeyNames())
                {
                    using (var s = signatures.OpenSubKey(name))
                    {
                        var ssid = s == null ? null : s.GetValue("FirstNetwork") as string;
                        var guid = s == null ? null : s.GetValue("ProfileGuid") as string;
                        if (ssid == null || guid == null) continue;
                        using (var p = profiles.OpenSubKey(guid))
                        {
                            var time = p == null ? null : p.GetValue("DateLastConnected") as byte[];
                            if (time == null || time.Length < 16) continue;
                            //Local time in SYSTEMTIME format
                            var when = new DateTime(BitConverter.ToUInt16(time, 0), BitConverter.ToUInt16(time, 2), BitConverter.ToUInt16(time, 6),
                                BitConverter.ToUInt16(time, 8), BitConverter.ToUInt16(time, 10), BitConverter.ToUInt16(time, 12));
                            DateTime before;
                            if (!lastUsed.TryGetValue(ssid, out before) || when > before) lastUsed[ssid] = when;
                        }
                    }
                }
            }
        }
        catch (Exception e)
        {
            Say("last used: " + e.Message);
        }
    }

    public string LastUsed(WifiNetwork n)
    {
        ReadLastUsed();
        DateTime when;
        if (!lastUsed.TryGetValue(n.Ssid, out when)) return Locale.Get("network.never");
        var ago = DateTime.Now - when;
        if (ago.TotalMinutes < 1) return Locale.Get("network.now");
        if (ago.TotalHours < 1) return Locale.Plural("network.minutes", (int)ago.TotalMinutes);
        if (when.Date == DateTime.Today) return Locale.Plural("network.hours", (int)ago.TotalHours);
        if (when.Date == DateTime.Today.AddDays(-1)) return Locale.Get("network.yesterday");
        return Locale.Format("network.last-used", when.ToString("d"));
    }

    // Connectivity by adapter ID
    void ReadReach()
    {
        reach.Clear();
        try
        {
            foreach (var p in NetInfo.GetConnectionProfiles())
            {
                var adapter = p.NetworkAdapter;
                if (adapter == null) continue;
                var r = Of(p.GetNetworkConnectivityLevel());
                var id = adapter.NetworkAdapterId.ToString("B").ToUpperInvariant();
                Reach before;
                if (!reach.TryGetValue(id, out before) || r > before) reach[id] = r;
            }
        }
        catch (Exception e)
        {
            Say("profiles: " + e.Message);
        }
    }

    static Reach Of(NetworkConnectivityLevel level)
    {
        if (level == NetworkConnectivityLevel.InternetAccess) return Reach.Internet;
        if (level == NetworkConnectivityLevel.ConstrainedInternetAccess) return Reach.Limited;
        if (level == NetworkConnectivityLevel.LocalAccess) return Reach.Local;
        return Reach.None;
    }

    Reach ReachOf(string adapterId)
    {
        Reach r;
        return reach.TryGetValue(adapterId.ToUpperInvariant(), out r) ? r : Reach.None;
    }

    static readonly string[] Virtual = { "virtual", "hyper-v", "vmware", "virtualbox", "vpn", "tap-", "wintun", "wireguard",
        "loopback", "bluetooth", "npcap", "kernel debug", "tunnel", "pseudo", "zerotier", "tailscale", "wan miniport", "filter-0", "packet scheduler-0" };

    // Exclude virtual adapters and VPNs
    void ReadWired()
    {
        var list = new List<Wired>();
        try
        {
            var all = NetworkInterface.GetAllNetworkInterfaces();
            foreach (var n in all)
            {
                if (n.NetworkInterfaceType != NetworkInterfaceType.Ethernet && n.NetworkInterfaceType != NetworkInterfaceType.GigabitEthernet
                    && n.NetworkInterfaceType != NetworkInterfaceType.FastEthernetT && n.NetworkInterfaceType != NetworkInterfaceType.FastEthernetFx) continue;
                //Windows lists filter drivers as separate adapters with the original name plus a suffix
                var filter = false;
                foreach (var other in all)
                    if (n.Name.Length > other.Name.Length && n.Name[other.Name.Length] == '-' &&
                        n.Name.StartsWith(other.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        filter = true;
                        break;
                    }
                if (filter) continue;
                var description = (n.Description + " " + n.Name).ToLowerInvariant();
                var skip = false;
                foreach (var v in Virtual)
                    if (description.Contains(v)) skip = true;
                if (skip || n.OperationalStatus == OperationalStatus.NotPresent) continue;
                var w = new Wired();
                w.Id = n.Id;
                w.Name = n.Name;
                w.Description = n.Description;
                w.Up = n.OperationalStatus == OperationalStatus.Up;
                w.Speed = w.Up ? n.Speed : 0;
                list.Add(w);
            }
        }
        catch (Exception e)
        {
            Say("adapters: " + e.Message);
        }
        WiredAdapters = list;
    }

    List<Guid> Interfaces()
    {
        var list = new List<Guid>();
        if (!opened) return list;
        IntPtr data;
        if (WlanEnumInterfaces(handle, IntPtr.Zero, out data) != 0) return list;
        try
        {
            var count = Marshal.ReadInt32(data);
            for (var i = 0; i < count; i++)
            {
                var item = data + 8 + i * 532;
                var guid = new byte[16];
                Marshal.Copy(item, guid, 0, 16);
                list.Add(new Guid(guid));
            }
        }
        finally
        {
            WlanFreeMemory(data);
        }
        return list;
    }

    void ReadWifi()
    {
        var interfaces = Interfaces();
        WifiPresent = interfaces.Count > 0 || wifiRadio != null;
        WifiOn = wifiRadio != null ? wifiRadio.State == RadioState.On : RadioOn(interfaces);

        var bySsid = new Dictionary<string, WifiNetwork>();
        var denied = false;
        foreach (var iface in interfaces)
        {
            var id = iface;
            IntPtr data;
            var result = WlanGetAvailableNetworkList(handle, ref id, 0, IntPtr.Zero, out data);
            if (result == 5)
            {
                denied = true;
                continue;
            }
            if (result != 0) continue;
            try
            {
                var count = Marshal.ReadInt32(data);
                for (var i = 0; i < count; i++)
                {
                    var n = ReadNetwork(data + 8 + i * 628, iface);
                    if (n.Ssid.Length == 0) continue;
                    WifiNetwork known;
                    if (bySsid.TryGetValue(n.Ssid, out known))
                    {
                        // Prefer the connected entry for each SSID, then a saved profile
                        var signal = Math.Max(known.Signal, n.Signal);
                        if (n.Connected || (!known.Connected && n.Saved && !known.Saved)) bySsid[n.Ssid] = n;
                        bySsid[n.Ssid].Signal = signal;
                    }
                    else bySsid[n.Ssid] = n;
                }
            }
            finally
            {
                WlanFreeMemory(data);
            }
        }
        LocationDenied = denied;

        var list = new List<WifiNetwork>(bySsid.Values);
        // Connected first, then saved. Sort each group by signal
        list.Sort(delegate(WifiNetwork a, WifiNetwork b)
        {
            if (a.Connected != b.Connected) return a.Connected ? -1 : 1;
            if (a.Saved != b.Saved) return a.Saved ? -1 : 1;
            if (a.Signal != b.Signal) return b.Signal.CompareTo(a.Signal);
            return string.Compare(a.Ssid, b.Ssid, StringComparison.CurrentCultureIgnoreCase);
        });
        Networks = WifiOn ? list : new List<WifiNetwork>();
    }

    static WifiNetwork ReadNetwork(IntPtr p, Guid iface)
    {
        var n = new WifiNetwork();
        n.Interface = iface;
        n.Profile = Marshal.PtrToStringUni(p) ?? "";
        var length = Math.Min(32, Marshal.ReadInt32(p + 512));
        n.SsidBytes = new byte[Math.Max(0, length)];
        Marshal.Copy(p + 516, n.SsidBytes, 0, n.SsidBytes.Length);
        n.Ssid = SsidText(n.SsidBytes);
        n.Connectable = Marshal.ReadInt32(p + 556) != 0;
        n.Signal = Marshal.ReadInt32(p + 604);
        n.Secure = Marshal.ReadInt32(p + 608) != 0;
        n.Auth = Marshal.ReadInt32(p + 612);
        n.Cipher = Marshal.ReadInt32(p + 616);
        var flags = Marshal.ReadInt32(p + 620);
        n.Connected = (flags & 1) != 0;
        return n;
    }

    static string SsidText(byte[] bytes)
    {
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch (Exception)
        {
            return Encoding.Default.GetString(bytes);
        }
    }

    bool RadioOn(List<Guid> interfaces)
    {
        foreach (var iface in interfaces)
        {
            var id = iface;
            int size, type;
            IntPtr data;
            if (WlanQueryInterface(handle, ref id, wlan_intf_opcode_radio_state, IntPtr.Zero, out size, out data, out type) != 0) continue;
            try
            {
                var phys = Marshal.ReadInt32(data);
                for (var i = 0; i < phys; i++)
                {
                    //Both switches must report dot11_radio_state_on (1)
                    var software = Marshal.ReadInt32(data + 4 + i * 12 + 4);
                    var hardware = Marshal.ReadInt32(data + 4 + i * 12 + 8);
                    if (software == 1 && hardware == 1) return true;
                }
            }
            finally
            {
                WlanFreeMemory(data);
            }
        }
        return false;
    }

    // Prefer the connection with better reach. Ethernet wins ties. Use the VPN only as a fallback.
    void ReadCurrent()
    {
        var s = new Status();
        var wifi = Networks.Find(delegate(WifiNetwork n) { return n.Connected; });
        var wifiReach = wifi != null ? WifiReach() : Reach.None;
        Wired cable = null;
        foreach (var w in WiredAdapters)
            if (w.Up && (cable == null || WiredReach(w) > WiredReach(cable))) cable = w;
        var cableReach = cable != null ? WiredReach(cable) : Reach.None;
        if (cable != null && cableReach > Reach.None && cableReach >= wifiReach)
        {
            s.Kind = Kind.Wired;
            s.Name = cable.Name;
            s.Reach = cableReach;
            Current = s;
            return;
        }
        if (wifi != null)
        {
            s.Kind = Kind.Wifi;
            s.Name = wifi.Ssid;
            s.Signal = wifi.Signal;
            // Windows is still checking connectivity
            s.Reach = wifiReach > Reach.None ? wifiReach : Reach.Local;
            Current = s;
            return;
        }
        try
        {
            var best = NetInfo.GetInternetConnectionProfile();
            if (best == null)
            {
                // Fall back to the profile with the best connectivity
                foreach (var p in NetInfo.GetConnectionProfiles())
                {
                    var r = Of(p.GetNetworkConnectivityLevel());
                    if (r == Reach.None || p.NetworkAdapter == null) continue;
                    if (best == null || r > Of(best.GetNetworkConnectivityLevel())) best = p;
                }
            }
            if (best != null)
            {
                s.Reach = Of(best.GetNetworkConnectivityLevel());
                s.Name = best.ProfileName ?? "";
                if (best.IsWlanConnectionProfile)
                {
                    //Windows 11 24H2 needs location access for Wi-Fi names. Signal bars still work without it.
                    s.Kind = Kind.Wifi;
                    s.Signal = Bars(best);
                }
                else s.Kind = Kind.Wired;
            }
        }
        catch (Exception e)
        {
            Say("connection: " + e.Message);
        }
        // The cable is up but Windows hasn't identified the network yet
        if (s.Kind == Kind.None && cable != null)
        {
            s.Kind = Kind.Wired;
            s.Name = cable.Name;
            s.Reach = Reach.Local;
        }
        Current = s;
    }

    static int Bars(ConnectionProfile p)
    {
        try
        {
            var bars = p.GetSignalBars();
            if (bars.HasValue) return bars.Value * 20;
        }
        catch (Exception)
        {
        }
        return 100;
    }

    public Reach WifiReach()
    {
        var best = Reach.None;
        foreach (var iface in Interfaces())
        {
            var r = ReachOf(iface.ToString("B"));
            if (r > best) best = r;
        }
        return best;
    }

    public Reach WiredReach(Wired w)
    {
        return ReachOf(w.Id);
    }

    // Scan results arrive asynchronously
    public void Scan()
    {
        Start();
        foreach (var iface in Interfaces())
        {
            var id = iface;
            WlanScan(handle, ref id, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        }
    }

    public async void SetWifi(bool on)
    {
        Start();
        try
        {
            if (wifiRadio != null)
            {
                var result = await wifiRadio.SetStateAsync(on ? RadioState.On : RadioState.Off);
                if (result != RadioAccessStatus.Allowed) Say("radio: " + result);
            }
            else
            {
                foreach (var iface in Interfaces()) SetRadio(iface, on);
            }
        }
        catch (Exception e)
        {
            Say("radio: " + e.Message);
        }
        Update();
        if (on) Scan();
    }

    void SetRadio(Guid iface, bool on)
    {
        // First PHY only. Leave the hardware switch alone
        var data = Marshal.AllocHGlobal(12);
        try
        {
            Marshal.WriteInt32(data, 0);
            Marshal.WriteInt32(data + 4, on ? 1 : 2);
            Marshal.WriteInt32(data + 8, on ? 1 : 2);
            var id = iface;
            var result = WlanSetInterface(handle, ref id, wlan_intf_opcode_radio_state, 12, data, IntPtr.Zero);
            if (result != 0) Say("radio state " + result);
        }
        finally
        {
            Marshal.FreeHGlobal(data);
        }
    }

    // Save a profile first if the network needs a password. Report rejected requests via Failed.
    public bool Connect(WifiNetwork n, string password)
    {
        Start();
        var profile = n.Profile;
        if (profile.Length == 0)
        {
            var xml = ProfileXml(n, password);
            if (xml == null)
            {
                Fail(n.Ssid, Locale.Get("network.needs-settings"));
                return false;
            }
            var iface = n.Interface;
            uint reason;
            var result = WlanSetProfile(handle, ref iface, 0, xml, null, true, IntPtr.Zero, out reason);
            if (result != 0)
            {
                Fail(n.Ssid, reason != 0 ? ReasonText((int)reason) : Locale.Format("network.rejected", result));
                return false;
            }
            profile = n.Ssid;
            fresh.Add(profile);
        }
        var p = new WLAN_CONNECTION_PARAMETERS();
        p.wlanConnectionMode = 0;
        p.strProfile = profile;
        p.dot11BssType = 1;
        var i = n.Interface;
        var r = WlanConnect(handle, ref i, ref p, IntPtr.Zero);
        if (r != 0)
        {
            Fail(n.Ssid, Locale.Format("network.error-code", r));
            return false;
        }
        Connecting = n.Ssid;
        return true;
    }

    public void Disconnect(WifiNetwork n)
    {
        Start();
        var iface = n.Interface;
        WlanDisconnect(handle, ref iface, IntPtr.Zero);
    }

    public void Forget(WifiNetwork n)
    {
        Start();
        if (!n.Saved) return;
        var iface = n.Interface;
        var result = WlanDeleteProfile(handle, ref iface, n.Profile, IntPtr.Zero);
        if (result != 0) Say("forget " + n.Ssid + ": " + result);
        Update();
    }

    // Details for the expanded row
    public Details DetailsOf(WifiNetwork wifi, Wired wired)
    {
        var d = new Details();
        var connected = wifi != null ? wifi.Connected : wired.Up;
        var n = connected ? InterfaceOf(wifi != null ? wifi.Interface.ToString("B") : wired.Id) : null;
        if (n != null) AddAddresses(d, n);
        if (wired != null)
        {
            if (wired.Up) d.Add(Locale.Get("network.connection-speed"), Speed(wired.Speed));
            if (n != null) d.Add(Locale.Get("network.mac"), Mac(n));
            return d;
        }
        d.Add(Locale.Get("network.ssid"), wifi.Ssid);
        d.Add(Locale.Get("network.signal"), wifi.Signal + "%");
        d.Add(Locale.Get("network.security"), SecurityName(wifi.Auth, wifi.Cipher));
        if (wifi.Connected)
        {
            string bssid;
            int frequency, rate;
            if (CurrentLink(wifi.Interface, out bssid, out frequency, out rate))
            {
                if (frequency > 0) d.Add(Locale.Get("network.frequency"), Locale.Format("network.mhz", frequency / 1000));
                d.Add(Locale.Get("network.bssid"), bssid);
                if (rate > 0) d.Add(Locale.Get("network.connection-speed"), Speed(rate * 1000L));
            }
        }
        if (n != null) d.Add(Locale.Get("network.mac"), Mac(n));
        return d;
    }

    static NetworkInterface InterfaceOf(string id)
    {
        try
        {
            foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                if (n.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) return n;
        }
        catch (Exception)
        {
        }
        return null;
    }

    static string Mac(NetworkInterface n)
    {
        var mac = n.GetPhysicalAddress().GetAddressBytes();
        return mac.Length == 0 ? "" : BitConverter.ToString(mac).Replace('-', ':');
    }

    void AddAddresses(Details d, NetworkInterface n)
    {
        try
        {
            var props = n.GetIPProperties();
            List<string> v4 = new List<string>(), v6 = new List<string>(), dns = new List<string>();
            foreach (var a in props.UnicastAddresses)
            {
                if (a.Address.AddressFamily == AddressFamily.InterNetwork) v4.Add(a.Address.ToString());
                else if (a.Address.AddressFamily == AddressFamily.InterNetworkV6 && !a.Address.IsIPv6LinkLocal) v6.Add(a.Address.ToString());
            }
            foreach (var a in props.DnsAddresses)
                if (a.AddressFamily == AddressFamily.InterNetwork) dns.Add(a.ToString());
            var gateway = "";
            foreach (var g in props.GatewayAddresses)
            {
                if (g.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                gateway = g.Address.ToString();
                break;
            }
            d.Add(Locale.Get("network.ipv4"), string.Join(", ", v4));
            d.Add(Locale.Get("network.gateway"), gateway);
            d.Add(Locale.Get("network.dns"), string.Join(", ", dns));
            if (v6.Count > 0) d.Add(Locale.Get("network.ipv6"), v6[0]);
        }
        catch (Exception e)
        {
            Say("addresses: " + e.Message);
        }
    }

    // Frequency in kHz, link speed in kbit/s
    bool CurrentLink(Guid iface, out string bssid, out int frequency, out int rate)
    {
        bssid = "";
        frequency = rate = 0;
        int size, type;
        IntPtr data;
        var id = iface;
        if (WlanQueryInterface(handle, ref id, wlan_intf_opcode_current_connection, IntPtr.Zero, out size, out data, out type) != 0) return false;
        var mac = new byte[6];
        try
        {
            Marshal.Copy(data + 560, mac, 0, 6);
            rate = Math.Max(Marshal.ReadInt32(data + 580), Marshal.ReadInt32(data + 584));
        }
        finally
        {
            WlanFreeMemory(data);
        }
        bssid = BitConverter.ToString(mac).Replace('-', ':');

        IntPtr list;
        if (WlanGetNetworkBssList(handle, ref id, IntPtr.Zero, 1, false, IntPtr.Zero, out list) != 0) return true;
        try
        {
            var count = Marshal.ReadInt32(list + 4);
            var other = new byte[6];
            for (var i = 0; i < count; i++)
            {
                //WLAN_BSS_ENTRY offsets are 40 for BSSID and 92 for frequency
                var entry = list + 8 + i * 360;
                Marshal.Copy(entry + 40, other, 0, 6);
                if (BitConverter.ToString(other) != BitConverter.ToString(mac)) continue;
                frequency = Marshal.ReadInt32(entry + 92);
                break;
            }
        }
        finally
        {
            WlanFreeMemory(list);
        }
        return true;
    }

    public static string Speed(long bitsPerSecond)
    {
        if (bitsPerSecond >= 1000000000) return Locale.Format("network.gbits", (bitsPerSecond / 1e9).ToString("0.#"));
        if (bitsPerSecond >= 1000000) return Locale.Format("network.mbits", bitsPerSecond / 1000000);
        return Locale.Format("network.kbits", bitsPerSecond / 1000);
    }

    public static string SecurityName(int auth, int cipher)
    {
        switch (auth)
        {
            case 1: return cipher == 0 ? Locale.Get("network.open") : "WEP";
            case 2: return "WEP";
            case 3: return Locale.Format("network.enterprise", "WPA");
            case 4: return Locale.Format("network.personal", "WPA");
            case 6: return Locale.Format("network.enterprise", "WPA2");
            case 7: return Locale.Format("network.personal", "WPA2");
            case 8: case 11: return Locale.Format("network.enterprise", "WPA3");
            case 9: return Locale.Format("network.personal", "WPA3");
            case 10: return Locale.Get("network.enhanced-open");
        }
        return Locale.Get("network.unknown");
    }

    //  Build the WLAN profile for a new connection
    static string ProfileXml(WifiNetwork n, string password)
    {
        string auth, encryption, key = null, keyType = "passPhrase";
        switch (n.Auth)
        {
            case 1:
                auth = "open";
                encryption = n.Cipher == 0 ? "none" : "WEP";
                if (n.Cipher != 0) { key = password; keyType = "networkKey"; }
                break;
            case 2: auth = "shared"; encryption = "WEP"; key = password; keyType = "networkKey"; break;
            case 4: auth = "WPAPSK"; encryption = n.Cipher == 2 ? "TKIP" : "AES"; key = password; break;
            case 7: auth = "WPA2PSK"; encryption = n.Cipher == 2 ? "TKIP" : "AES"; key = password; break;
            case 9: auth = "WPA3SAE"; encryption = "AES"; key = password; break;
            case 10: auth = "OWE"; encryption = "AES"; break;
            default: return null;
        }
        var hex = new StringBuilder();
        foreach (var b in n.SsidBytes) hex.Append(b.ToString("X2"));
        var name = SecurityElement.Escape(n.Ssid);
        var x = new StringBuilder();
        x.Append("<?xml version=\"1.0\"?>\n<WLANProfile xmlns=\"http://www.microsoft.com/networking/WLAN/profile/v1\">\n");
        x.Append("<name>").Append(name).Append("</name>\n");
        x.Append("<SSIDConfig><SSID><hex>").Append(hex).Append("</hex><name>").Append(name).Append("</name></SSID></SSIDConfig>\n");
        x.Append("<connectionType>ESS</connectionType>\n<connectionMode>auto</connectionMode>\n");
        x.Append("<MSM><security><authEncryption><authentication>").Append(auth).Append("</authentication><encryption>")
            .Append(encryption).Append("</encryption><useOneX>false</useOneX></authEncryption>\n");
        if (key != null)
        {
            x.Append("<sharedKey><keyType>").Append(keyType).Append("</keyType><protected>false</protected><keyMaterial>")
                .Append(SecurityElement.Escape(key)).Append("</keyMaterial></sharedKey>\n");
        }
        x.Append("</security></MSM>\n</WLANProfile>\n");
        return x.ToString();
    }

    void Fail(string ssid, string why)
    {
        Say("connect " + ssid + ": " + why);
        if (Connecting == ssid) Connecting = "";
        if (Failed != null) Failed(ssid, why);
    }

    //Called on a WLAN service thread
    void OnNotify(ref WLAN_NOTIFICATION_DATA data, IntPtr context)
    {
        if (data.NotificationSource != WLAN_NOTIFICATION_SOURCE_ACM) return;
        var code = data.NotificationCode;
        string profile = null;
        var reason = 0;
        if ((code == acm_connection_complete || code == acm_connection_attempt_fail) && data.pData != IntPtr.Zero && data.dwDataSize >= 564)
        {
            profile = Marshal.PtrToStringUni(data.pData + 4);
            reason = Marshal.ReadInt32(data.pData + 560);
        }
        var why = reason != 0 ? ReasonText(reason) : null;
        Dispatcher.UIThread.Post(delegate { Notified(code, profile, reason, why); });
    }

    void Notified(int code, string profile, int reason, string why)
    {
        if (code == acm_connection_complete && profile != null)
        {
            if (reason == 0)
            {
                fresh.Remove(profile);
                if (Connecting == profile) Connecting = "";
            }
            else Failure(profile, why);
        }
        else if (code == acm_connection_attempt_fail && profile != null) Failure(profile, why);
        Soon();
    }

    void Failure(string profile, string why)
    {
        // Drop the new profile if the password was wrong
        if (fresh.Remove(profile))
        {
            foreach (var iface in Interfaces())
            {
                var id = iface;
                WlanDeleteProfile(handle, ref id, profile, IntPtr.Zero);
            }
        }
        Fail(profile, why ?? Locale.Get("network.error"));
    }

    static string ReasonText(int reason)
    {
        var sb = new StringBuilder(512);
        try
        {
            if (WlanReasonCodeToString(reason, sb.Capacity, sb, IntPtr.Zero) == 0 && sb.Length > 0) return sb.ToString().Trim();
        }
        catch (Exception)
        {
        }
        return Locale.Format("network.error-code", reason);
    }

    // Map 0-100% to the icon theme's signal levels
    public static string Level(int signal)
    {
        if (signal >= 80) return "excellent";
        if (signal >= 55) return "good";
        if (signal >= 30) return "ok";
        if (signal >= 5) return "weak";
        return "none";
    }

    // Segoe Fluent Wi-Fi glyphs, strongest first
    public static string WifiGlyph(int signal)
    {
        switch (Level(signal))
        {
            case "excellent": return "";
            case "good": return "";
            case "ok": return "";
            default: return "";
        }
    }

    // Wi-Fi error, limited Wi-Fi, Ethernet, limited Ethernet, offline
    public static string Glyph(Status s, bool wifiOn)
    {
        if (s.Kind == Kind.Wifi) return s.Reach == Reach.Internet ? WifiGlyph(s.Signal) : "";
        if (s.Kind == Kind.Wired) return s.Reach == Reach.Internet ? "" : "";
        return wifiOn ? "" : "";
    }

    const uint WLAN_NOTIFICATION_SOURCE_ACM = 0x8;
    const int acm_connection_complete = 10;
    const int acm_connection_attempt_fail = 11;
    const int wlan_intf_opcode_radio_state = 4;
    const int wlan_intf_opcode_current_connection = 7;

    [StructLayout(LayoutKind.Sequential)]
    struct WLAN_NOTIFICATION_DATA
    {
        public uint NotificationSource;
        public int NotificationCode;
        public Guid InterfaceGuid;
        public int dwDataSize;
        public IntPtr pData;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WLAN_CONNECTION_PARAMETERS
    {
        public int wlanConnectionMode;
        [MarshalAs(UnmanagedType.LPWStr)] public string strProfile;
        public IntPtr pDot11Ssid;
        public IntPtr pDesiredBssidList;
        public int dot11BssType;
        public uint dwFlags;
    }

    delegate void WlanNotify(ref WLAN_NOTIFICATION_DATA data, IntPtr context);

    [DllImport("wlanapi.dll")]
    static extern uint WlanOpenHandle(uint clientVersion, IntPtr reserved, out uint negotiatedVersion, out IntPtr handle);

    [DllImport("wlanapi.dll")]
    static extern uint WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);

    [DllImport("wlanapi.dll")]
    static extern void WlanFreeMemory(IntPtr memory);

    [DllImport("wlanapi.dll")]
    static extern uint WlanScan(IntPtr handle, ref Guid iface, IntPtr ssid, IntPtr ie, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern uint WlanGetAvailableNetworkList(IntPtr handle, ref Guid iface, uint flags, IntPtr reserved, out IntPtr list);

    [DllImport("wlanapi.dll")]
    static extern uint WlanQueryInterface(IntPtr handle, ref Guid iface, int opcode, IntPtr reserved, out int size, out IntPtr data, out int valueType);

    [DllImport("wlanapi.dll")]
    static extern uint WlanSetInterface(IntPtr handle, ref Guid iface, int opcode, int size, IntPtr data, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern uint WlanGetNetworkBssList(IntPtr handle, ref Guid iface, IntPtr ssid, int bssType, bool securityEnabled, IntPtr reserved, out IntPtr list);

    // Settings uses this interface for airplane mode
    [ComImport, Guid("DB3AFBFB-08E6-46C6-AA70-BF9A34C30AB7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IRadioManager
    {
        [PreserveSig] int IsRMSupported(out uint supported);
        [PreserveSig] int GetUIRadioInstances([MarshalAs(UnmanagedType.IUnknown)] out object instances);
        [PreserveSig] int GetSystemRadioState(out int enabled, out int hardwareSwitch, out int reason);
        [PreserveSig] int SetSystemRadioState(int enabled);
        [PreserveSig] int Refresh();
        [PreserveSig] int OnHardwareSliderChange(int a, int b);
    }

    [DllImport("wlanapi.dll")]
    static extern uint WlanConnect(IntPtr handle, ref Guid iface, ref WLAN_CONNECTION_PARAMETERS parameters, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern uint WlanDisconnect(IntPtr handle, ref Guid iface, IntPtr reserved);

    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)]
    static extern uint WlanSetProfile(IntPtr handle, ref Guid iface, uint flags, string xml, string security, bool overwrite, IntPtr reserved, out uint reason);

    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)]
    static extern uint WlanDeleteProfile(IntPtr handle, ref Guid iface, string name, IntPtr reserved);

    [DllImport("wlanapi.dll")]
    static extern uint WlanRegisterNotification(IntPtr handle, uint source, bool ignoreDuplicate, WlanNotify callback, IntPtr context, IntPtr reserved, out uint previous);

    [DllImport("wlanapi.dll", CharSet = CharSet.Unicode)]
    static extern uint WlanReasonCodeToString(int reason, int size, StringBuilder text, IntPtr reserved);
}